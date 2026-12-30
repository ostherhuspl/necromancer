using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

internal sealed record CaptureRequest(CaptureMode Mode, GameProcess? Game, int Seconds, string Scenario, string PowerLine);
internal sealed record SessionResult(string Directory, BenchmarkRun Benchmark, string Text, CaptureReport Report)
{
    public bool Partial => Report.Partial;
}
internal sealed record SessionProgress(HardwareSample? Hardware, int Samples, double Seconds);
internal sealed record GpuSummary(GpuInfo Info, int MemorySamples, double? PeakDedicatedMiB, int EngineSamples,
    double? PeakEngine, int TemperatureSamples, double? PeakTemperatureC);
internal sealed record CaptureReport(string Version, Guid RunId, DateTimeOffset StartedUtc, long OriginQpc, long Frequency,
    CaptureRequest Request, string PowerLineAtFinish, bool Partial, int SampleCount, double? CpuPeak,
    double? RamPeak, double? DiskPeak, double? GpuEnginePeak, double? CollectorCpuPeak, double? CollectorRamPeak,
    double? PagesPeak, int HighRamWithReads, double? RamAtLeast90Seconds, double? RamAtLeast95Seconds,
    double? LongestSampleInterval, string? InventoryNote, GpuSummary[] Gpus, string? TopPrivateMemory,
    string FrameStatus, int ObservedChains, int RejectedFrameRows, int UndisplayedRows, FrameStats? FrameStats,
    IReadOnlyList<Finding> Findings, FrameIssue FrameIssue, string? FrameDetail);

[SupportedOSPlatform("windows")]
internal static class Session
{
    public const string Version = "1.0.0-rc.5";
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static async Task<SessionResult> RunAsync(string directory, CaptureRequest request,
        IProgress<SessionProgress> progress, Func<string> powerLine, CancellationToken token)
    {
        var origin = Stopwatch.GetTimestamp();
        var utc = DateTimeOffset.UtcNow;
        var runId = Guid.NewGuid();
        long frequency = Stopwatch.Frequency;
        var samples = new List<HardwareSample>();
        var reportFrame = Frames.Empty("Frame capture was disabled for this session.");
        string? topMemory = null, gpuError = null;
        string rawPath = Path.Combine(directory, "presentmon.raw.csv");
        bool partial = false;
        using var sessionStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<FrameCapture>? frameTask = request.Game is { } game && request.Mode != CaptureMode.Hardware
            ? CaptureFramesAsync(game, request.Seconds, rawPath, sessionStop.Token) : null;

        try
        {
            if (request.Mode != CaptureMode.FramesOnly)
            {
                using var telemetry = new WindowsTelemetry();
                gpuError = telemetry.GpuError;
                using var hardwareFile = CreateCsv(directory, "hardware.csv",
                    "Timestamp,Elapsed seconds,Sample interval seconds,CPU utilization,Physical Memory Load,GPU Load,Disk active time,VRAM usage %,Necromancer CPU %,Necromancer RAM MiB,Pages input per sec,Page reads per sec,GPU dedicated MiB all adapters,GPU shared MiB all adapters,Available RAM MiB,Commit load %,QPC ticks,Read seconds");
                using var gpuFile = CreateCsv(directory, "adapters.csv",
                    "Timestamp,QPC ticks,Adapter LUID,Adapter,Vendor ID,Device ID,Busiest GPU engine %,Dedicated VRAM used MiB,Dedicated VRAM capacity MiB,Shared GPU memory used MiB,Shared GPU memory capacity MiB,WDDM sensor index 0 temperature C,WDDM temperature warning C");

                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                while (await timer.WaitForNextTickAsync(token))
                {
                    var s = telemetry.Sample();
                    samples.Add(s);
                    double elapsed = (s.Qpc - origin) / (double)frequency;
                    hardwareFile.WriteLine(FormattableString.Invariant(
                        $"{s.Utc:o},{elapsed:F3},{s.Interval:F3},{Csv(s.Cpu)},{Csv(s.Ram)},{Csv(s.Counters.BusiestEngine)},{Csv(s.Counters.Disk)},,{Csv(s.CollectorCpu)},{s.CollectorMiB:F2},{Csv(s.Counters.Pages)},{Csv(s.Counters.Reads)},{Csv(s.Counters.DedicatedMiB)},{Csv(s.Counters.SharedMiB)},{Csv(s.RamAvailable)},{Csv(s.Commit)},{s.Qpc},{s.ReadSeconds:F4}"));
                    foreach (var g in s.Gpus)
                        gpuFile.WriteLine(FormattableString.Invariant(
                            $"{s.Utc:o},{s.Qpc},{g.Info.Id},{Quoted(g.Info.Name)},{g.Info.VendorId:x4},{g.Info.DeviceId:x4},{Csv(g.Load?.EnginePercent)},{Csv(g.Load?.DedicatedMiB)},{Csv(g.Info.DedicatedCapacityMiB)},{Csv(g.Load?.SharedMiB)},{g.Info.SharedCapacityMiB:F2},{Csv(g.TemperatureC)},{Csv(g.Info.ThermalWarningC)}"));
                    if (samples.Count % 15 == 1) topMemory = WindowsTelemetry.TopMemory();
                    progress.Report(new(s, samples.Count, elapsed));

                    if (elapsed >= request.Seconds && (frameTask is null || frameTask.IsCompleted)) break;
                    if (elapsed > request.Seconds + 20) break;
                }
            }
            if (frameTask is not null) reportFrame = await frameTask;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            partial = true;
            if (frameTask is not null)
            {
                try { await frameTask; }
                catch (OperationCanceledException) { }
                reportFrame = Frames.Empty("Frame capture was stopped early. Partial frame evidence is excluded.");
            }
        }
        finally
        {
            await sessionStop.CancelAsync();
            if (frameTask is not null)
            {
                try { await frameTask; }
                catch (OperationCanceledException) { }
            }
            if (File.Exists(rawPath)) File.Delete(rawPath);
        }

        string endPowerLine = powerLine();
        if (request.PowerLine != endPowerLine) endPowerLine = "Changed";
        var frameStats = Frames.Summarize(reportFrame.Frames, frequency, request.Seconds);
        var links = Diagnostics.Align(reportFrame.Frames, samples, frequency);
        if (links.Length > 0)
        {
            using var frameFile = CreateCsv(directory, "frames.csv",
                "Timestamp,Elapsed seconds,Display QPC ticks,DisplayedTime,Nearest hardware QPC ticks,Hardware offset ms");
            foreach (var link in links)
            {
                var frame = link.Frame;
                double elapsed = (frame.Qpc - origin) / (double)frequency;
                double? offset = link.Sample is { } sample ? 1000d * (sample.Qpc - frame.Qpc) / frequency : null;
                frameFile.WriteLine(FormattableString.Invariant(
                    $"{utc.AddSeconds(elapsed):o},{elapsed:F6},{frame.Qpc},{frame.Milliseconds:F4},{link.Sample?.Qpc},{Csv(offset)}"));
            }
        }

        var gpus = samples.SelectMany(s => s.Gpus).GroupBy(g => g.Info.Id)
            .Select(g => new GpuSummary(g.First().Info, g.Count(v => v.Load?.DedicatedMiB is not null),
                g.Max(v => v.Load?.DedicatedMiB), g.Count(v => v.Load?.EnginePercent is not null),
                g.Max(v => v.Load?.EnginePercent), g.Count(v => v.TemperatureC is not null),
                g.Max(v => v.TemperatureC))).ToArray();
        var report = new CaptureReport(Version, runId, utc, origin, frequency, request, endPowerLine, partial,
            samples.Count, samples.Max(s => s.Cpu), samples.Max(s => s.Ram), samples.Max(s => s.Counters.Disk),
            samples.Max(s => s.Counters.BusiestEngine), samples.Max(s => s.CollectorCpu),
            samples.Max(s => (double?)s.CollectorMiB), samples.Max(s => s.Counters.Pages),
            samples.Count(s => s.Ram >= 90 && s.Counters.Reads > 0), ThresholdDuration(90), ThresholdDuration(95),
            samples.Max(s => (double?)s.Interval), gpuError, gpus, topMemory, reportFrame.Status, reportFrame.Chains,
            reportFrame.Rejected, reportFrame.Undisplayed, frameStats, Diagnostics.Analyze(samples, links, frameStats),
            reportFrame.Issue, reportFrame.Detail);
        string text = Render(report);
        File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(report, Json));
        File.WriteAllText(Path.Combine(directory, "report.txt"), text);
        return new(directory, new(request.Game?.Name ?? "", request.Scenario, request.Seconds, endPowerLine,
            request.Mode, frameStats, !partial, runId), text, report);

        double? ThresholdDuration(double threshold)
        {
            if (samples.Count < 2 || !samples.Any(s => s.Ram.HasValue)) return null;
            return samples.Zip(samples.Skip(1), (a, b) => a.Ram >= threshold && b.Ram >= threshold && b.Interval <= 2
                ? (b.Qpc - a.Qpc) / (double)frequency : 0).Sum();
        }
    }

    private static async Task<FrameCapture> CaptureFramesAsync(GameProcess game, int seconds, string path,
        CancellationToken token)
    {
        try { return await PresentMon.CaptureAsync(game, seconds, path, token); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            return new([], 0, 0, 0, "PresentMon could not complete its capture. " + ex.Message, FrameIssue.PresentMonFailed);
        }
    }

    private static StreamWriter CreateCsv(string directory, string filename, string header)
    {
        var file = new StreamWriter(new FileStream(Path.Combine(directory, filename), FileMode.CreateNew,
            FileAccess.Write, FileShare.Read), new UTF8Encoding(false)) { AutoFlush = true };
        file.WriteLine(header);
        return file;
    }

    private static string Csv(double? value) => value?.ToString("F3", CultureInfo.InvariantCulture) ?? "";
    private static string Quoted(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string Render(CaptureReport r)
    {
        var text = new StringBuilder()
            .AppendLine($"NECROMANCER {r.Version} | Session report").AppendLine()
            .AppendLine($"Started {r.StartedUtc:u} | {r.Request.Mode} | {r.SampleCount} hardware samples")
            .AppendLine($"Game: {r.Request.Game?.Name ?? "None selected"} | Workload: {r.Request.Scenario}")
            .AppendLine($"Power at start / finish: {r.Request.PowerLine} / {r.PowerLineAtFinish}")
            .AppendLine(r.Partial ? "Session was stopped early." : "Session finished.")
            .AppendLine($"Peak CPU {Shown(r.CpuPeak, "%")} | Peak RAM {Shown(r.RamPeak, "%")} | Peak disk activity {Shown(r.DiskPeak, "%")}")
            .AppendLine($"Collector peak CPU {Shown(r.CollectorCpuPeak, "%")} | Peak working set {Shown(r.CollectorRamPeak, " MiB")}")
            .AppendLine($"Estimated time at RAM ≥90%: {Shown(r.RamAtLeast90Seconds, " s")} | ≥95%: {Shown(r.RamAtLeast95Seconds, " s")}")
            .AppendLine($"Peak pages input/sec: {Shown(r.PagesPeak, "")} | High RAM plus page reads: {r.HighRamWithReads} samples")
            .AppendLine($"Longest interval: {Shown(r.LongestSampleInterval, " s")}")
            .AppendLine().AppendLine("Graphics adapters");
        if (r.Gpus.Length == 0) text.AppendLine(r.InventoryNote ?? "No DXGI hardware adapters were sampled.");
        foreach (var g in r.Gpus)
            text.AppendLine($"{g.Info.Name} {g.Info.Id} | Engine {Shown(g.PeakEngine, "%")} peak ({g.EngineSamples} samples)")
                .AppendLine($"  Dedicated {Shown(g.PeakDedicatedMiB, " MiB")} peak ({g.MemorySamples} samples) / {Shown(g.Info.DedicatedCapacityMiB, " MiB")} capacity")
                .AppendLine($"  WDDM peak {Shown(g.PeakTemperatureC, " C")} ({g.TemperatureSamples} samples) | Warning {Shown(g.Info.ThermalWarningC, " C")}");
        text.AppendLine().AppendLine("Frame pacing").AppendLine(r.FrameStatus);
        if (r.FrameDetail is not null) text.AppendLine(r.FrameDetail);
        text.AppendLine($"Observed chains: {r.ObservedChains} | Rejected rows: {r.RejectedFrameRows} | Undisplayed PID rows: {r.UndisplayedRows}");
        if (r.FrameStats is { } s)
            text.AppendLine($"Displayed FPS {s.DisplayFps:F1} | 1% low {s.OnePercentLow:F1} | P95 {s.P95Ms:F2} ms | P99 {s.P99Ms:F2} ms")
                .AppendLine($"Timestamp span {s.SpanSeconds:F1} s ({s.Coverage:P0} of planned duration).");
        text.AppendLine().AppendLine("Evidence");
        foreach (var f in r.Findings)
            text.AppendLine(f.Title).AppendLine(f.Evidence).AppendLine(f.Interpretation).AppendLine();
        if (r.TopPrivateMemory is not null)
            text.AppendLine("Last process memory snapshot").AppendLine(r.TopPrivateMemory).AppendLine();
        return text.AppendLine("Capture did not apply any repairs. Review local files before sharing.").ToString();

        static string Shown(double? value, string unit) => value.HasValue ? $"{value:F1}{unit}" : "Unavailable";
    }
}
