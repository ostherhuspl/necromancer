using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

internal readonly record struct AdapterId(uint High, uint Low)
{
    public override string ToString() => $"0x{High:x8}:0x{Low:x8}";
}

internal sealed record AdapterLoad(double? EnginePercent, double? DedicatedMiB, double? SharedMiB);
internal sealed record CounterSample(double? Disk, double? Pages, double? Reads,
    double? BusiestEngine, double? DedicatedMiB, double? SharedMiB,
    IReadOnlyDictionary<AdapterId, AdapterLoad> Adapters);

internal sealed partial class Counters : IDisposable
{
    private const uint FormatDouble = 0x200;
    private const uint NoCap100 = 0x8000;
    private const uint MoreData = 0x800007d2;
    private const double MiB = 1048576d;

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint Open(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint AddEnglish(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll", EntryPoint = "PdhCollectQueryData", ExactSpelling = true)]
    private static extern uint Collect(IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhCloseQuery", ExactSpelling = true)]
    private static extern uint Close(IntPtr query);

    [StructLayout(LayoutKind.Sequential)]
    private struct Value { public uint Status; public double Number; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Item { public IntPtr Name; public Value Data; }

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterValue", ExactSpelling = true)]
    private static extern uint ReadValue(IntPtr counter, uint format, IntPtr type, out Value value);

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW", ExactSpelling = true)]
    private static extern uint ReadArray(IntPtr counter, uint format, ref uint bytes, ref uint count, IntPtr buffer);

    private IntPtr query, gpu, disk, pages, reads, dedicated, shared;
    private bool primed;

    public Counters()
    {
        if (Open(null, IntPtr.Zero, out query) != 0)
        {
            query = IntPtr.Zero;
            return;
        }
        gpu = Add(@"\GPU Engine(*)\Utilization Percentage");
        disk = Add(@"\PhysicalDisk(_Total)\% Idle Time");
        pages = Add(@"\Memory\Pages Input/sec");
        reads = Add(@"\Memory\Page Reads/sec");
        dedicated = Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        shared = Add(@"\GPU Adapter Memory(*)\Shared Usage");
        primed = Collect(query) == 0;
    }

    private IntPtr Add(string path) => AddEnglish(query, path, IntPtr.Zero, out var item) == 0 ? item : IntPtr.Zero;

    private static double? Scalar(IntPtr counter) =>
        counter != IntPtr.Zero && ReadValue(counter, FormatDouble, IntPtr.Zero, out var value) == 0 &&
        Valid(value) ? value.Number : null;

    private static bool Valid(Value value) => value.Status <= 1 && double.IsFinite(value.Number) && value.Number >= 0;

    private static List<(string Name, double Number)> Instances(IntPtr counter)
    {
        var entries = new List<(string, double)>();
        if (counter == IntPtr.Zero) return entries;
        uint bytes = 0, count = 0;
        var format = FormatDouble | NoCap100;
        if (ReadArray(counter, format, ref bytes, ref count, IntPtr.Zero) != MoreData ||
            bytes == 0 || bytes > 16 * 1024 * 1024) return entries;
        uint allocated = bytes;
        var buffer = Marshal.AllocHGlobal((int)allocated);
        try
        {
            if (ReadArray(counter, format, ref bytes, ref count, buffer) != 0) return entries;
            int size = Marshal.SizeOf<Item>();
            for (int i = 0; i < count && i < allocated / size; i++)
            {
                var item = Marshal.PtrToStructure<Item>(IntPtr.Add(buffer, i * size));
                if (Valid(item.Data) && Marshal.PtrToStringUni(item.Name) is { } name)
                    entries.Add((name, item.Data.Number));
            }
            return entries;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public CounterSample Read()
    {
        if (query == IntPtr.Zero || Collect(query) != 0)
            return new(null, null, null, null, null, null, new Dictionary<AdapterId, AdapterLoad>());
        var utilization = primed ? Instances(gpu) : [];
        var idle = primed ? Scalar(disk) : null;
        var pageRate = primed ? Scalar(pages) : null;
        var readRate = primed ? Scalar(reads) : null;
        primed = true;
        return Group(utilization, Instances(dedicated), Instances(shared),
            idle.HasValue ? Math.Clamp(100d - idle.Value, 0, 100) : null, pageRate, readRate);
    }

    internal static CounterSample Group(IEnumerable<(string Name, double Number)> utilization,
        IEnumerable<(string Name, double Number)> dedicated, IEnumerable<(string Name, double Number)> shared,
        double? disk = null, double? pages = null, double? reads = null)
    {
        var engines = new Dictionary<(AdapterId Adapter, string Engine), double>();
        foreach (var item in utilization)
        {
            var match = InstancePattern().Match(item.Name);
            if (!match.Success || !match.Groups[3].Success) continue;
            var key = (Id(match), match.Groups[3].Value);
            engines[key] = engines.GetValueOrDefault(key) + item.Number;
        }

        var peakByAdapter = engines.GroupBy(entry => entry.Key.Adapter)
            .ToDictionary(g => g.Key, g => Math.Clamp(g.Max(e => e.Value), 0, 100));
        var dedicatedByAdapter = MemoryByAdapter(dedicated);
        var sharedByAdapter = MemoryByAdapter(shared);
        var adapters = peakByAdapter.Keys.Union(dedicatedByAdapter.Keys).Union(sharedByAdapter.Keys)
            .ToDictionary(id => id, id => new AdapterLoad(Find(peakByAdapter, id), Find(dedicatedByAdapter, id),
                Find(sharedByAdapter, id)));
        return new(disk, pages, reads, peakByAdapter.Count == 0 ? null : peakByAdapter.Values.Max(),
            dedicatedByAdapter.Count == 0 ? null : dedicatedByAdapter.Values.Sum(),
            sharedByAdapter.Count == 0 ? null : sharedByAdapter.Values.Sum(), adapters);

        static double? Find(Dictionary<AdapterId, double> map, AdapterId key) =>
            map.TryGetValue(key, out double value) ? value : null;

        static Dictionary<AdapterId, double> MemoryByAdapter(IEnumerable<(string Name, double Number)> instances)
        {
            var result = new Dictionary<AdapterId, double>();
            foreach (var item in instances)
            {
                var match = InstancePattern().Match(item.Name);
                if (!match.Success) continue;
                var id = Id(match);
                result[id] = result.GetValueOrDefault(id) + item.Number / MiB;
            }
            return result;
        }

        static AdapterId Id(Match match) => new(Convert.ToUInt32(match.Groups[1].Value, 16),
            Convert.ToUInt32(match.Groups[2].Value, 16));
    }

    [GeneratedRegex(@"^(?:pid_\d+_)?luid_0x([0-9a-f]{1,8})_0x([0-9a-f]{1,8})_(?:(phys_\d+_eng_\d+)(?:_.*)?|phys_\d+(?:#\d+)?)$", RegexOptions.IgnoreCase)]
    private static partial Regex InstancePattern();

    public void Dispose()
    {
        if (query != IntPtr.Zero) Close(query);
        query = IntPtr.Zero;
    }
}
