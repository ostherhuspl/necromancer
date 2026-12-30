using System.Diagnostics;
using System.Runtime.Versioning;

if (args is ["--idle-child"])
{
    await Task.Delay(TimeSpan.FromMinutes(1));
    return;
}

var tests = new (string Name, Action Run)[]
{
    ("PDH assigns process engine samples by adapter and engine", AdapterGrouping),
    ("PDH missing adapters remain missing", MissingAdapters),
    ("DXGI and WDDM structures match the Windows x64 ABI", GpuAbi),
    ("WDDM sentinel temperatures are unavailable", Temperature),
    ("Game picker prioritizes named windows and hides background processes by default", PickerWindows),
    ("Game picker keeps only an explicitly selected running instance", PickerIdentity),
    ("PresentMon explains ETW access denial without assuming it from exit 6", TraceFailures),
    ("Results distinguish memory pressure from supported automatic repairs", RecommendRepairs),
    ("Batch fixes require consent and journal each verified setting", ApplyRecommended),
    ("PresentMon v2 accepts only selected PID and valid display rows", FrameParsing),
    ("PresentMon rejects ambiguous swap chains and unsupported schemas", AmbiguousChains),
    ("Frame metrics use displayed intervals", FrameMetrics),
    ("Correlation rejects late and slow hardware samples", Correlation),
    ("Diagnostic findings require repeated matched samples", Evidence),
    ("Benchmark enforces coverage and matching workloads", Benchmark),
    ("A repair cannot write without explicit consent", Consent),
    ("A repair stores original state and verifies rollback after restart", Rollback),
    ("A failed write leaves a journal for reconciliation", Recover),
    ("A stale preview and an outside change cannot replace user settings", Conflict),
    ("Repair journal locking prevents concurrent writes", Locking)
};
foreach (var test in tests)
{
    test.Run();
    Console.WriteLine("PASS " + test.Name);
}
if (OperatingSystem.IsWindows()) WindowsProbes();
else Console.WriteLine("SKIP Windows API probes (requires Windows).");

static void AdapterGrouping()
{
    var sample = Counters.Group(
        [("pid_22_luid_0x00000000_0x000012ab_phys_0_eng_0_engtype_3D", 25),
         ("pid_23_luid_0x00000000_0x000012ab_phys_0_eng_0_engtype_3D#1", 49),
         ("pid_25_luid_0x00000000_0x000012ab_phys_0_eng_1_engtype_Video", 14),
         ("pid_26_luid_0x00000000_0x000012ff_phys_0_eng_0_engtype_3D", 30)],
        [("luid_0x00000000_0x000012ab_phys_0", 2 * 1048576d),
         ("luid_0x00000000_0x000012ff_phys_0", 3 * 1048576d), ("_Total", 8 * 1048576d)],
        [("luid_0x00000000_0x000012ab_phys_0", 1 * 1048576d)]);
    var main = sample.Adapters[new(0, 0x12ab)];
    Check(main == new AdapterLoad(74, 2, 1) && sample.DedicatedMiB == 5 && sample.BusiestEngine == 74);
    Check(sample.Adapters[new(0, 0x12ff)] == new AdapterLoad(30, 3, null));
}

static void MissingAdapters()
{
    var absent = Counters.Group([], [("unrecognized", 0)], []);
    Check(absent.DedicatedMiB is null && absent.BusiestEngine is null && absent.Adapters.Count == 0);
    var zero = Counters.Group([], [("luid_0xffffffff_0x00ff_phys_0", 0)], []);
    Check(zero.DedicatedMiB == 0 && zero.Adapters[new(uint.MaxValue, 0xff)].DedicatedMiB == 0);
}

static void GpuAbi() => Check(WindowsGpu.ValidAbi());

static void Temperature() => Check(WindowsGpu.DecodeTemperature(637) == 63.7 &&
    WindowsGpu.DecodeTemperature(0) is null && WindowsGpu.DecodeTemperature(null) is null &&
    WindowsGpu.DecodeTemperature(uint.MaxValue) is null);

static void PickerWindows()
{
    var audio = new GameWindow(new GameProcess(5100, "AudioHelper", 100), "");
    var first = new GameWindow(new GameProcess(8100, "Game-Win64-Shipping", 200), "A Game");
    var second = new GameWindow(new GameProcess(3900, "Browser", 300), "Browser");
    Check(GameTargets.List([audio, second, first], includeBackground: false).SequenceEqual([first, second]));
    Check(GameTargets.List([audio, second, first], includeBackground: true).SequenceEqual([first, second, audio]));
    Check(first.ToString() == "A Game (Game-Win64-Shipping)");
    Check(audio.ToString() == "AudioHelper (PID 5100)");
}

static void PickerIdentity()
{
    var prior = new GameProcess(8100, "Game", 200);
    var reopened = prior with { StartUtcTicks = 300 };
    var window = new GameWindow(reopened, "A Game");
    Check(GameTargets.SelectionIndex([window], prior) == -1);
    Check(GameTargets.SelectionIndex([window], null) == -1);
    Check(GameTargets.SelectionIndex([window], reopened) == 0);
    Check(GameTargets.SelectionIndex([], reopened) == -1);
}

static void TraceFailures()
{
    var denied = PresentMon.FailedCapture(6, "warning: elevated privilege may be needed.\r\nerror: failed to start trace session: access denied.\r\n");
    Check(denied.Issue == FrameIssue.TraceAccessDenied && denied.Detail?.Contains("access denied") == true);
    Check(PresentMon.FailedCapture(6, "").Issue == FrameIssue.TraceStartupFailed);
    Check(PresentMon.FailedCapture(6, "error: a trace session named \"Test\" is already running.").Issue == FrameIssue.TraceSessionConflict);
    Check(PresentMon.FailedCapture(2, "error: access denied.").Issue == FrameIssue.PresentMonFailed);
}

static CaptureReport MemoryCapture() =>
    new("test", Guid.NewGuid(), DateTimeOffset.UtcNow, 0, 1000,
        new(CaptureMode.Combined, new GameProcess(2030, "ExampleGame", 1), 60, "", "AC"), "AC",
        false, 60, 65, 94.4, 10.6, 92, .9, 134, 45000, 49, 48, 0, 1, null, [], null,
        "Windows denied access to the frame trace.", 0, 0, 0, null, [], FrameIssue.TraceAccessDenied, "access denied");

static void RecommendRepairs() => InTemp(folder =>
{
    var report = MemoryCapture();
    var backend = new TestBackend { Value = Repairs.Balanced, Priority = Repairs.Normal };
    var repairs = new Repairs(folder, backend);
    var review = Results.Review(report, repairs);
    var text = Results.Summary(report, review);
    Check(review.Changes.Length == 0 && backend.Writes == 0);
    Check(text.Contains("49 of 60") && text.Contains("administrator approval") && text.Contains("No supported"));
    backend.Value = Repairs.Saver;
    Check(Results.Review(report with { Partial = true }, repairs).Changes.Length == 0);
});

static void ApplyRecommended() => InTemp(folder =>
{
    var backend = new TestBackend { Priority = Repairs.BelowNormal };
    var repairs = new Repairs(folder, backend);
    var review = Results.Review(MemoryCapture(), repairs);
    Check(review.Changes.Length == 2);
    Check(Results.Apply(review, repairs, consent: false).Count == 0 && backend.Writes == 0);
    backend.Priority = Repairs.Normal;
    var outcomes = Results.Apply(review, repairs, consent: true);
    Check(outcomes[0].Confirmed?.State == RepairState.Applied && outcomes[1].Error is not null && backend.Writes == 1);
    Check(repairs.ReadEntry(RepairKind.NormalPriority) is null && repairs.ReadEntry(RepairKind.BalancedPlan) is not null);
    Check(repairs.Rollback(outcomes[0].Confirmed!, true).State == RepairState.Restored && backend.Value == Repairs.Saver);
});

static void FrameParsing()
{
    InTemp(folder =>
    {
        string file = Csv(folder, """
            Application,ProcessID,SwapChainAddress,CPUStartQPC,DisplayLatency,DisplayedTime
            "Game, Name",123,A,10000,7.5,16.75
            Other,456,A,10000,5,120
            Game,123,A,10012,99,NA
            Game,123,A,10030,-1,100
            Game,123,A,10500,1,16
            Game,123,A,10033,5,50
            Game,123,B,10066,5,12
            Game,123,A,10092,80,30
            Game,123,A,10050,5,0
            """);
        var capture = Frames.Read(file, 123, 10_000, 10_100, 1000);
        Check(capture.Frames.Length == 2 && capture.Chains == 2 && capture.Undisplayed == 1 && capture.Rejected == 4);
        Check(capture.Frames[0] == new DisplayFrame(10_008, 16.75, "A") &&
            capture.Frames[1] == new DisplayFrame(10_038, 50, "A"));
    });
}

static void AmbiguousChains()
{
    InTemp(folder =>
    {
        string file = Csv(folder, """
            ProcessID,SwapChainAddress,CPUStartQPC,DisplayLatency,DisplayedTime
            123,A,1000,1,16
            123,B,1002,1,16
            """);
        Check(Frames.Read(file, 123, 999, 3000, 1000) is { Chains: 2, Frames.Length: 0 });
        File.WriteAllText(file, "ProcessID,FPS\n123,60");
        Check(Frames.Read(file, 123, 999, 3000, 1000).Status.Contains("expected QPC"));
    });
}

static void FrameMetrics()
{
    var frames = Enumerable.Range(0, 100).Select(i => new DisplayFrame(i * 16, i == 98 ? 50 : 16, "0")).ToArray();
    var stats = Frames.Summarize(frames, 1000, 2)!;
    Check(stats.Count == 100 && stats.MedianMs == 16 && stats.OnePercentLow == 20 && stats.SpanSeconds == 1.584);
    Check(Math.Abs(stats.DisplayFps - 1000d / 16.34) < 1e-10);
}

static void Correlation()
{
    var frames = new[] { new DisplayFrame(1000, 80, "A"), new DisplayFrame(1800, 80, "A"),
        new DisplayFrame(3000, 80, "A"), new DisplayFrame(5000, 80, "A"), new DisplayFrame(6000, 80, "A") };
    var links = Diagnostics.Align(frames, [Sample(1700), Sample(3000, read: .3), Sample(5000, interval: 3)], 1000);
    Check(links[0].Sample?.Qpc == 1700 && links[1].Sample?.Qpc == 1700);
    Check(links.Skip(2).All(link => link.Sample is null));
}

static void Evidence()
{
    var frames = Enumerable.Range(0, 120).Select(i => new DisplayFrame(i * 25, i is 0 or 41 or 82 ? 70 : 17, "A")).ToArray();
    var stats = Frames.Summarize(frames, 1000, 3)!;
    var samples = new[] { Sample(0), Sample(1000), Sample(2000) };
    var linked = Diagnostics.Align(frames, samples, 1000);
    var findings = Diagnostics.Analyze(samples, linked, stats);
    Check(findings.Any(f => f.Title == "Repeated overlap with high RAM plus page reads"));
    var withoutHardware = Diagnostics.Analyze([], Diagnostics.Align(frames, [], 1000), stats);
    Check(withoutHardware.Count == 1 && withoutHardware[0].Evidence.Contains("0/120 frames had"));
}

static void Benchmark()
{
    var stats = new FrameStats(130, 60, 33, 16, 25, 30, 58, 58d / 60);
    var baseline = new BenchmarkRun("Game", "same route", 60, "AC", CaptureMode.Combined, stats, true, Guid.NewGuid());
    var followup = baseline with { RunId = Guid.NewGuid(), Mode = CaptureMode.FramesOnly, Stats = stats with { DisplayFps = 66, P99Ms = 28 } };
    var match = Diagnostics.Compare(baseline, followup);
    Check(match.Comparable && Math.Abs(match.FpsPercent!.Value - 10) < 1e-9 && match.P99Milliseconds == -2);
    Check(!Diagnostics.Compare(baseline, baseline).Comparable);
    Check(!Diagnostics.Compare(baseline, followup with { Seconds = 90 }).Comparable);
    Check(!Diagnostics.Compare(baseline, followup with { Scenario = "another route" }).Comparable);
    Check(!Diagnostics.Compare(baseline, followup with { PowerLine = "Changed" }).Comparable);
    Check(!Diagnostics.Compare(baseline, followup with { Stats = stats with { Coverage = .7 } }).Comparable);
    Check(!Diagnostics.Compare(baseline, followup with { Completed = false }).Comparable);
}

static void Consent() => InTemp(folder =>
{
    var backend = new TestBackend();
    var repairs = new Repairs(folder, backend);
    RepairPlan plan = repairs.Preview(RepairKind.BalancedPlan, null);
    Throws<InvalidOperationException>(() => repairs.Apply(plan, false));
    Check(backend.Writes == 0 && repairs.ReadEntry(plan.Kind) is null);
    var entry = repairs.Apply(plan, true);
    Throws<InvalidOperationException>(() => repairs.Rollback(entry, false));
    Check(backend.Writes == 1);
});

static void Rollback() => InTemp(folder =>
{
    var backend = new TestBackend();
    var repairs = new Repairs(folder, backend);
    var plan = repairs.Preview(RepairKind.BalancedPlan, null);
    var entry = repairs.Apply(plan, true);
    Check(backend.Value == Repairs.Balanced && entry.State == RepairState.Applied);
    var restarted = new Repairs(folder, backend);
    Check(restarted.ReadEntry(plan.Kind)?.Plan.Original == Repairs.Saver);
    Check(restarted.Rollback(entry, true).State == RepairState.Restored && backend.Value == Repairs.Saver);
    Throws<InvalidOperationException>(() => restarted.Rollback(entry, true));
});

static void Recover() => InTemp(folder =>
{
    var backend = new TestBackend { FailAfterWrite = true };
    var repairs = new Repairs(folder, backend);
    var plan = repairs.Preview(RepairKind.BalancedPlan, null);
    Throws<IOException>(() => repairs.Apply(plan, true));
    Check(backend.Value == Repairs.Balanced);
    var pending = repairs.ReadEntry(plan.Kind)!;
    Check(pending.State == RepairState.Pending);
    backend.FailAfterWrite = false;
    Check(repairs.Rollback(pending, true).State == RepairState.Restored && backend.Value == Repairs.Saver);
});

static void Conflict() => InTemp(folder =>
{
    var backend = new TestBackend();
    var repairs = new Repairs(folder, backend);
    var plan = repairs.Preview(RepairKind.BalancedPlan, null);
    backend.Value = "external";
    Throws<InvalidOperationException>(() => repairs.Apply(plan, true));
    Check(backend.Writes == 0);
    backend.Value = Repairs.Saver;
    var entry = repairs.Apply(plan, true);
    backend.Value = "external";
    Throws<InvalidOperationException>(() => repairs.Rollback(entry, true));
    Check(backend.Value == "external" && repairs.ReadEntry(plan.Kind)?.State == RepairState.Applied);
    Check(repairs.Keep(entry, true).State == RepairState.Kept && backend.Writes == 1);
});

static void Locking() => InTemp(folder =>
{
    var backend = new TestBackend();
    var repairs = new Repairs(folder, backend);
    using var locked = new FileStream(Path.Combine(folder, "changes.lock"), FileMode.OpenOrCreate,
        FileAccess.ReadWrite, FileShare.None);
    Throws<IOException>(() => repairs.Apply(repairs.Preview(RepairKind.BalancedPlan, null), true));
    Check(backend.Writes == 0);
});

[SupportedOSPlatform("windows")]
static void WindowsProbes()
{
    using var telemetry = new WindowsTelemetry();
    Thread.Sleep(1200);
    var sample = telemetry.Sample();
    Check(sample.Cpu is >= 0 and <= 100 && sample.Ram is >= 0 and <= 100 &&
        sample.Commit is >= 0 && sample.CollectorMiB > 0);
    Check(sample.Gpus.All(gpu => gpu.TemperatureC is null or > 0));
    Console.WriteLine($"PASS Windows CPU, memory, commit and DXGI probe. {sample.Gpus.Length} hardware adapter(s) exposed.");

    var runningTargets = GameTargets.Discover(includeBackground: true);
    Check(runningTargets.All(choice => choice.Process.Pid != Environment.ProcessId && choice.Process.StartUtcTicks > 0));
    Console.WriteLine($"PASS Windows process enumeration for the game picker ({runningTargets.Length} eligible processes).");

    IRepairBackend backend = new WindowsRepairBackend();
    Check(Guid.TryParse(backend.Read(RepairKind.BalancedPlan, null), out _));
    Console.WriteLine("PASS Read-only active Windows power plan probe.");
    using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--idle-child")
        { UseShellExecute = false, CreateNoWindow = true })!;
    try
    {
        child.PriorityClass = ProcessPriorityClass.BelowNormal;
        var target = new GameProcess(child.Id, child.ProcessName, child.StartTime.ToUniversalTime().Ticks);
        InTemp(folder =>
        {
            var repairs = new Repairs(folder, backend);
            var entry = repairs.Apply(repairs.Preview(RepairKind.NormalPriority, target), true);
            Check(backend.Read(RepairKind.NormalPriority, target) == Repairs.Normal);
            Check(repairs.Rollback(entry, true).State == RepairState.Restored);
            Check(backend.Read(RepairKind.NormalPriority, target) == Repairs.BelowNormal);
            Throws<InvalidOperationException>(() => backend.Read(RepairKind.NormalPriority, target with { StartUtcTicks = 1 }));
        });
        Console.WriteLine("PASS Native change and rollback on a disposable test process.");
    }
    finally { if (!child.HasExited) { child.Kill(); child.WaitForExit(); } }

    InTemp(folder =>
    {
        var request = new CaptureRequest(CaptureMode.Hardware, null, 2, "CI hardware capture", "AC");
        var result = Session.RunAsync(folder, request, new Progress<SessionProgress>(), () => "AC", CancellationToken.None)
            .GetAwaiter().GetResult();
        Check(!result.Partial && File.ReadLines(Path.Combine(folder, "hardware.csv")).Count() >= 3);
        Check(File.Exists(Path.Combine(folder, "adapters.csv")) && File.Exists(Path.Combine(folder, "report.json")));
    });
    Console.WriteLine("PASS Windows capture-to-report integration.");
}

static HardwareSample Sample(long qpc, double interval = 1, double read = .02) =>
    new(qpc, DateTimeOffset.UnixEpoch, interval, read, 96, 95, 512, 60, .2, 70,
        new CounterSample(93, 10, 4, null, null, null, new Dictionary<AdapterId, AdapterLoad>()), []);

static string Csv(string folder, string contents)
{
    var path = Path.Combine(folder, "frames.csv");
    File.WriteAllText(path, contents);
    return path;
}

static void InTemp(Action<string> test)
{
    string path = Directory.CreateTempSubdirectory("necromancer-tests-").FullName;
    try { test(path); }
    finally { Directory.Delete(path, true); }
}

static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Test assertion failed.");
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}.");
}

internal sealed class TestBackend : IRepairBackend
{
    public string Value { get; set; } = Repairs.Saver;
    public int Writes { get; private set; }
    public bool FailAfterWrite { get; set; }
    public string Priority { get; set; } = Repairs.Normal;
    public string Read(RepairKind kind, GameProcess? target) => kind == RepairKind.BalancedPlan ? Value : Priority;

    public void Write(RepairKind kind, GameProcess? target, string value)
    {
        if (kind == RepairKind.BalancedPlan) Value = value;
        else Priority = value;
        Writes++;
        if (FailAfterWrite) throw new IOException("Injected post-write failure.");
    }
}
