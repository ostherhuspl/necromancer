using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

internal enum RepairKind { BalancedPlan, NormalPriority }
internal enum RepairState { Pending, Applied, Restored, Kept }
internal sealed record RepairPlan(RepairKind Kind, GameProcess? Target, string Original, string Proposed);
internal sealed record RepairEntry(Guid Id, RepairPlan Plan, RepairState State, DateTimeOffset ConsentUtc,
    DateTimeOffset UpdatedUtc);

internal interface IRepairBackend
{
    string Read(RepairKind kind, GameProcess? target);
    void Write(RepairKind kind, GameProcess? target, string value);
}

internal sealed class Repairs(string directory, IRepairBackend backend)
{
    internal const string Saver = "a1841308-3541-4fab-bc81-f71556f20b4a";
    internal const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    internal const string Normal = "32", BelowNormal = "16384", Idle = "64";

    public RepairPlan Preview(RepairKind kind, GameProcess? target)
    {
        if (kind == RepairKind.NormalPriority && target is null)
            throw new InvalidOperationException("Select the running game first.");
        return Suggest(kind, target) ?? throw new InvalidOperationException(kind == RepairKind.BalancedPlan
            ? "This repair requires the Windows Power saver plan to be active."
            : "This repair requires a game running at Idle or Below normal priority.");
    }

    internal RepairPlan? Suggest(RepairKind kind, GameProcess? target)
    {
        if (kind == RepairKind.BalancedPlan) target = null;
        if (kind == RepairKind.NormalPriority && target is null) return null;
        var plan = new RepairPlan(kind, target, backend.Read(kind, target),
            kind == RepairKind.BalancedPlan ? Balanced : Normal);
        return Valid(plan) ? plan : null;
    }

    public RepairEntry Apply(RepairPlan plan, bool consent)
    {
        RequireConsent(consent);
        if (!Valid(plan)) throw new InvalidOperationException("The selected repair is outside its permitted scope.");
        using var guard = Lock();
        if (ReadEntry(plan.Kind) is { State: RepairState.Pending or RepairState.Applied })
            throw new InvalidOperationException("Resolve the existing journal entry before applying this repair.");
        if (backend.Read(plan.Kind, plan.Target) != plan.Original)
            throw new InvalidOperationException("The setting changed after preview. Review the repair again.");
        var entry = new RepairEntry(Guid.NewGuid(), plan, RepairState.Pending, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        Save(entry);
        if (backend.Read(plan.Kind, plan.Target) != plan.Original)
            throw new InvalidOperationException("The setting changed before the write. The recovery journal is available.");
        backend.Write(plan.Kind, plan.Target, plan.Proposed);
        if (backend.Read(plan.Kind, plan.Target) != plan.Proposed)
            throw new InvalidOperationException("Windows did not confirm the requested value. The recovery journal is available.");
        return Update(entry, RepairState.Applied);
    }

    public RepairEntry Rollback(RepairEntry expected, bool consent)
    {
        RequireConsent(consent);
        using var guard = Lock();
        var entry = RequireActive(expected);
        var plan = entry.Plan;
        var current = backend.Read(plan.Kind, plan.Target);
        if (current != plan.Original)
        {
            if (current != plan.Proposed)
                throw new InvalidOperationException("The current value differs from both recorded values. Windows was left as found.");
            backend.Write(plan.Kind, plan.Target, plan.Original);
            if (backend.Read(plan.Kind, plan.Target) != plan.Original)
                throw new InvalidOperationException("Windows did not confirm restoration. The recovery journal is still available.");
        }
        return Update(entry, RepairState.Restored);
    }

    public RepairEntry Keep(RepairEntry expected, bool consent)
    {
        RequireConsent(consent);
        using var guard = Lock();
        return Update(RequireActive(expected), RepairState.Kept);
    }

    private RepairEntry RequireActive(RepairEntry expected)
    {
        var entry = ReadEntry(expected.Plan.Kind);
        if (entry?.Id != expected.Id || entry.State is not (RepairState.Pending or RepairState.Applied))
            throw new InvalidOperationException("The recovery journal changed. Review it again.");
        return entry;
    }

    private RepairEntry Update(RepairEntry entry, RepairState state)
    {
        var updated = entry with { State = state, UpdatedUtc = DateTimeOffset.UtcNow };
        Save(updated);
        return updated;
    }

    public RepairEntry? ReadEntry(RepairKind kind)
    {
        var path = EntryPath(kind);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 16_384) throw new InvalidDataException("The recovery journal exceeds its size limit.");
        var entry = JsonSerializer.Deserialize<RepairEntry>(File.ReadAllText(path));
        if (entry is null || entry.Plan is null || entry.Plan.Kind != kind || !Valid(entry.Plan) ||
            !Enum.IsDefined(entry.State) || entry.Id == Guid.Empty)
            throw new InvalidDataException("The recovery journal is invalid.");
        return entry;
    }

    private void Save(RepairEntry entry)
    {
        var path = EntryPath(entry.Plan.Kind);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entry);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private string EntryPath(RepairKind kind) => Path.Combine(directory, kind switch
    {
        RepairKind.BalancedPlan => "power-plan.json",
        RepairKind.NormalPriority => "process-priority.json",
        _ => throw new InvalidOperationException("Unknown repair.")
    });

    private FileStream Lock()
    {
        Directory.CreateDirectory(directory);
        return new FileStream(Path.Combine(directory, "changes.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private static void RequireConsent(bool consent)
    {
        if (!consent) throw new InvalidOperationException("Explicit consent is required.");
    }

    private static bool Valid(RepairPlan plan) => plan.Kind switch
    {
        RepairKind.BalancedPlan => plan.Target is null && plan.Original == Saver && plan.Proposed == Balanced,
        RepairKind.NormalPriority => plan.Target is { Pid: > 4, StartUtcTicks: > 0, Name.Length: > 0 } &&
            plan.Target.Pid != Environment.ProcessId && (plan.Original is BelowNormal or Idle) && plan.Proposed == Normal,
        _ => false
    };
}

[SupportedOSPlatform("windows")]
internal sealed class WindowsRepairBackend : IRepairBackend
{
    private const uint QueryLimitedInformation = 0x1000;
    private const uint SetInformation = 0x0200;

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerGetActiveScheme(IntPtr key, out IntPtr guid);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSetActiveScheme(IntPtr key, in Guid guid);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr pointer);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit,
        out long kernel, out long user);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetPriorityClass(SafeProcessHandle process);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern bool SetPriorityClass(SafeProcessHandle process, uint priority);

    public string Read(RepairKind kind, GameProcess? target)
    {
        if (kind == RepairKind.BalancedPlan)
        {
            Check(PowerGetActiveScheme(IntPtr.Zero, out var guid));
            try { return Marshal.PtrToStructure<Guid>(guid).ToString(); }
            finally { LocalFree(guid); }
        }
        using var handle = OpenGame(target!, QueryLimitedInformation);
        uint priority = GetPriorityClass(handle);
        if (priority == 0) throw new System.ComponentModel.Win32Exception();
        return priority.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public void Write(RepairKind kind, GameProcess? target, string value)
    {
        if (kind == RepairKind.BalancedPlan)
        {
            Check(PowerSetActiveScheme(IntPtr.Zero, Guid.Parse(value)));
            return;
        }
        using var handle = OpenGame(target!, QueryLimitedInformation | SetInformation);
        if (!SetPriorityClass(handle, uint.Parse(value, System.Globalization.CultureInfo.InvariantCulture)))
            throw new System.ComponentModel.Win32Exception();
    }

    private static SafeProcessHandle OpenGame(GameProcess target, uint access)
    {
        using var process = target.OpenMatchingProcess();
        var handle = OpenProcess(access, false, target.Pid);
        try
        {
            if (handle.IsInvalid || !GetProcessTimes(handle, out long created, out _, out _, out _))
                throw new System.ComponentModel.Win32Exception();
            if (DateTime.FromFileTimeUtc(created).Ticks != target.StartUtcTicks)
                throw new InvalidOperationException("The original game process is no longer available.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void Check(uint error)
    {
        if (error != 0) throw new System.ComponentModel.Win32Exception((int)error);
    }
}
