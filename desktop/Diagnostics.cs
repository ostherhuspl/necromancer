internal enum CaptureMode { Hardware, Combined, FramesOnly }
internal sealed record Finding(string Title, string Evidence, string Interpretation);
internal sealed record FrameLink(DisplayFrame Frame, HardwareSample? Sample);
internal sealed record BenchmarkRun(string Process, string Scenario, int Seconds, string PowerLine,
    CaptureMode Mode, FrameStats? Stats, bool Completed, Guid RunId);
internal sealed record BenchmarkResult(string Description, double? FpsPercent = null,
    double? OnePercentLowPercent = null, double? P99Milliseconds = null)
{
    public bool Comparable => FpsPercent.HasValue;
}

internal static class Diagnostics
{
    internal static FrameLink[] Align(DisplayFrame[] frames, IReadOnlyList<HardwareSample> samples, long frequency)
    {
        if (samples.Count == 0) return frames.Select(frame => new FrameLink(frame, null)).ToArray();
        int i = 0;
        var links = new FrameLink[frames.Length];
        for (int j = 0; j < frames.Length; j++)
        {
            var frame = frames[j];
            while (i + 1 < samples.Count &&
                Distance(samples[i + 1].Qpc, frame.Qpc) < Distance(samples[i].Qpc, frame.Qpc)) i++;
            var closest = samples[i];
            bool within = Distance(closest.Qpc, frame.Qpc) <= frequency * .75 &&
                closest.ReadSeconds <= .25 && closest.Interval <= 2;
            links[j] = new(frame, within ? closest : null);
        }
        return links;

        static long Distance(long first, long second) => Math.Abs(first - second);
    }

    internal static IReadOnlyList<Finding> Analyze(IReadOnlyList<HardwareSample> samples,
        FrameLink[] links, FrameStats? stats)
    {
        var findings = new List<Finding>();
        if (samples.Count > 0)
        {
            int ramSamples = samples.Count(s => s.Ram.HasValue);
            int ram = samples.Count(s => s.Ram >= 90);
            int ramPaging = samples.Count(s => s.Ram >= 90 && s.Counters.Reads > 0);
            int measuredPaging = samples.Count(s => s.Ram >= 90 && s.Counters.Reads.HasValue);
            findings.Add(new("System memory",
                ramSamples > 0
                    ? $"{ram}/{ramSamples} measured samples at or above 90% RAM. Disk-backed page reads in {ramPaging}/{measuredPaging} measured high-RAM samples."
                    : "Windows did not provide physical memory load during this capture.",
                ramPaging >= 3 ? "Memory pressure is plausible. Repeat the workload with unnecessary applications closed." :
                    "The capture has insufficient concurrent high-RAM and page-read observations for a memory-pressure finding."));

            int cpu = samples.Count(s => s.Cpu >= 95);
            if (cpu > 0)
                findings.Add(new("High total CPU load", $"{cpu}/{samples.Count(s => s.Cpu.HasValue)} measured samples at or above 95% total CPU.",
                    "Total utilization can hide a saturated thread. Check the game and competing processes."));

            foreach (var adapter in samples.SelectMany(s => s.Gpus).GroupBy(g => g.Info.Id))
            {
                var info = adapter.First().Info;
                var all = adapter.ToArray();
                var warning = info.ThermalWarningC;
                int measured = all.Count(g => g.TemperatureC.HasValue);
                int hot = all.Count(g => warning.HasValue && g.TemperatureC >= warning);
                if (hot > 0)
                    findings.Add(new("Driver thermal warning", $"{info.Name} {info.Id}: {hot}/{measured} temperature samples reached the driver threshold ({warning:F1} C).",
                        "The driver reported a thermal warning threshold crossing. This observation alone cannot establish clock throttling."));
                if (info.DedicatedCapacityMiB is > 0)
                {
                    int used = all.Count(g => g.Load?.DedicatedMiB.HasValue == true);
                    int high = all.Count(g => g.Load?.DedicatedMiB / info.DedicatedCapacityMiB >= .9);
                    if (high > 0)
                        findings.Add(new("High dedicated GPU memory allocation",
                            $"{info.Name} {info.Id}: {high}/{used} samples at or above 90% of DXGI dedicated capacity.",
                            "Allocation is a screening signal. Per-process budget pressure and memory evictions were not measured."));
                }
            }
        }

        if (stats is null || stats.Count < 120)
        {
            findings.Add(new("Frame evidence unavailable",
                "At least 120 valid displayed frames are required for correlation findings.",
                "Hardware observations cannot establish the timing of stutter on their own."));
            return findings;
        }

        double threshold = Math.Max(33.3, stats.MedianMs * 2);
        var spikes = links.Where(link => link.Frame.Milliseconds >= threshold).ToArray();
        var nearSpikes = spikes.Where(link => link.Sample is not null).Select(link => link.Sample!).DistinctBy(s => s.Qpc).ToArray();
        var matched = links.Count(link => link.Sample is not null);
        findings.Add(new("Frame pacing",
            $"{spikes.Length}/{links.Length} displayed frames were at or above {threshold:F1} ms. " +
            $"{matched}/{links.Length} frames had a nearby hardware sample; spikes covered {nearSpikes.Length} distinct samples.",
            "A match is a host-wide observation within 0.75 seconds. It gives context and cannot establish a cause or identify the renderer GPU."));
        if (nearSpikes.Length >= 3)
        {
            CountSignal("high RAM plus page reads", s => s.Ram.HasValue && s.Counters.Reads.HasValue,
                s => s.Ram >= 90 && s.Counters.Reads > 0);
            CountSignal("high total CPU", s => s.Cpu.HasValue, s => s.Cpu >= 95);
            CountSignal("high disk activity", s => s.Counters.Disk.HasValue, s => s.Counters.Disk >= 90);
            foreach (var gpu in nearSpikes.SelectMany(s => s.Gpus).Select(g => g.Info).DistinctBy(g => g.Id))
            {
                GpuSample? ForAdapter(HardwareSample sample) => Array.Find(sample.Gpus, g => g.Info.Id == gpu.Id);
                CountSignal($"busy GPU engine on {gpu.Name} {gpu.Id}", s => ForAdapter(s)?.Load?.EnginePercent is not null,
                    s => ForAdapter(s)?.Load?.EnginePercent >= 95);
                if (gpu.ThermalWarningC is double limit)
                    CountSignal($"driver thermal warning on {gpu.Name} {gpu.Id}", s => ForAdapter(s)?.TemperatureC is not null,
                        s => ForAdapter(s)?.TemperatureC >= limit);
            }
        }
        return findings;

        void CountSignal(string title, Func<HardwareSample, bool> available, Func<HardwareSample, bool> detected)
        {
            int eligible = nearSpikes.Count(available);
            int count = nearSpikes.Count(s => available(s) && detected(s));
            if (count < 3) return;
            int sessionEligible = samples.Count(available);
            int sessionCount = samples.Count(s => available(s) && detected(s));
            findings.Add(new("Repeated overlap with " + title,
                $"{count}/{eligible} measured samples near slow frames. Session-wide: {sessionCount}/{sessionEligible}.",
                "Check whether the same pattern repeats in a matched run before changing settings."));
        }
    }

    internal static BenchmarkResult Compare(BenchmarkRun before, BenchmarkRun after)
    {
        if (before.RunId == after.RunId) return new("Choose two separate captures.");
        if (before.Mode == CaptureMode.Hardware || after.Mode == CaptureMode.Hardware ||
            !before.Completed || !after.Completed || before.Stats is not { Count: >= 120, Coverage: >= .8 } a ||
            after.Stats is not { Count: >= 120, Coverage: >= .8 } b)
            return new("Both runs need a completed frame capture, at least 120 valid frames and 80% timestamp span.");
        if (before.Seconds != after.Seconds || before.PowerLine != after.PowerLine ||
            before.PowerLine is not ("AC" or "Battery") || before.Process != after.Process ||
            string.IsNullOrWhiteSpace(before.Scenario) || before.Scenario != after.Scenario)
            return new("Match the game, workload label, planned duration and AC or battery state in both runs.");
        if (Math.Abs(a.SpanSeconds - b.SpanSeconds) > before.Seconds * .1)
            return new("Measured frame spans differ by more than 10% of the planned duration.");

        string type = before.Mode == after.Mode ? "Before and after" : "Collector on/off";
        return new($"{type} comparison. Deltas are follow-up minus baseline. Use the same scene, settings and route. Workload equivalence is user-declared.",
            100 * (b.DisplayFps / a.DisplayFps - 1), 100 * (b.OnePercentLow / a.OnePercentLow - 1), b.P99Ms - a.P99Ms);
    }
}
