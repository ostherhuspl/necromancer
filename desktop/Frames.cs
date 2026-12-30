using System.Diagnostics;
using System.Globalization;
using Microsoft.VisualBasic.FileIO;

internal sealed record DisplayFrame(long Qpc, double Milliseconds, string Chain);
internal enum FrameIssue { None, TraceAccessDenied, TraceSessionConflict, TraceStartupFailed, PresentMonFailed }
internal sealed record FrameCapture(DisplayFrame[] Frames, int Chains, int Rejected, int Undisplayed,
    string Status, FrameIssue Issue = FrameIssue.None, string? Detail = null);
internal sealed record FrameStats(int Count, double DisplayFps, double OnePercentLow, double MedianMs,
    double P95Ms, double P99Ms, double SpanSeconds, double Coverage);

internal static class Frames
{
    public const int Limit = 500_000;
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

    public static FrameCapture Read(string path, int pid, long start, long end, long frequency)
    {
        if (!File.Exists(path)) return Empty("PresentMon produced no CSV. ETW may require permissions for this process.");
        if (new FileInfo(path).Length > 128 * 1024 * 1024)
            return Empty("PresentMon output exceeded the 128 MiB safety limit.");
        using var parser = new TextFieldParser(path) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = true };
        parser.SetDelimiters(",");
        var header = parser.ReadFields();
        if (header is null) return Empty("PresentMon produced an empty CSV.");

        int process = Index("ProcessID"), qpc = Index("CPUStartQPC"), chain = Index("SwapChainAddress"),
            displayed = Index("DisplayedTime"), latency = Index("DisplayLatency");
        if (new[] { process, qpc, chain, displayed, latency }.Any(i => i < 0))
            return Empty("PresentMon CSV did not include the expected QPC and display columns.");

        var results = new List<DisplayFrame>();
        int rejected = 0, undisplayed = 0;
        while (!parser.EndOfData)
        {
            string[]? fields;
            try { fields = parser.ReadFields(); }
            catch (MalformedLineException) { rejected++; continue; }

            if (fields is null || fields.Length != header.Length)
            {
                rejected++;
                continue;
            }
            if (!int.TryParse(fields[process], NumberStyles.Integer, Culture, out var owner) || owner != pid) continue;
            if (fields[displayed].Equals("NA", StringComparison.OrdinalIgnoreCase))
            {
                undisplayed++;
                continue;
            }
            if (fields[chain].Length == 0 || !long.TryParse(fields[qpc], NumberStyles.None, Culture, out long cpu) ||
                cpu < start || cpu > end || !Positive(fields[displayed], out double ms) ||
                !double.TryParse(fields[latency], NumberStyles.Float, Culture, out double lag) ||
                !double.IsFinite(lag) || lag < 0 || lag > 10_000)
            {
                rejected++;
                continue;
            }

            long display = cpu + (long)Math.Round(lag * frequency / 1000d);
            if (display > end)
            {
                rejected++;
                continue;
            }
            if (results.Count == Limit) return Empty("PresentMon output exceeded the frame-count safety limit.");
            results.Add(new(display, ms, fields[chain]));
        }
        var groups = results.GroupBy(frame => frame.Chain, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        if (groups.Length == 0) return new([], 0, rejected, undisplayed, "No usable displayed frames for the selected process. Check that the selected window belongs to the running game.");
        if (groups.Length > 1 && groups[1].Count() >= groups[0].Count() * .85)
            return new([], groups.Length, rejected, undisplayed,
                "Two swap chains recorded similar frame counts. Use a scene with one dominant chain.");
        var selected = groups[0].OrderBy(frame => frame.Qpc).DistinctBy(frame => frame.Qpc).ToArray();
        return new(selected, groups.Length, rejected + groups[0].Count() - selected.Length, undisplayed,
            $"Captured {selected.Length:N0} displayed frames on the dominant swap chain.");

        int Index(string name) => Array.FindIndex(header, value => value.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    internal static FrameCapture Empty(string status) => new([], 0, 0, 0, status);

    private static bool Positive(string value, out double number) =>
        double.TryParse(value, NumberStyles.Float, Culture, out number) &&
        double.IsFinite(number) && number > 0 && number <= 10_000;

    public static FrameStats? Summarize(DisplayFrame[] frames, long frequency, int plannedSeconds)
    {
        if (frames.Length < 2) return null;
        var sorted = frames.Select(frame => frame.Milliseconds).Order().ToArray();
        int tail = (int)Math.Ceiling(sorted.Length * .01);
        var span = (frames[^1].Qpc - frames[0].Qpc) / (double)frequency;
        if (span <= 0) return null;
        return new(sorted.Length, 1000 / sorted.Average(), 1000 / sorted[^tail..].Average(),
            Percentile(sorted, .5), Percentile(sorted, .95), Percentile(sorted, .99), span,
            Math.Clamp(span / plannedSeconds, 0, 1));
    }

    private static double Percentile(double[] sorted, double percentile) =>
        sorted[Math.Max(0, (int)Math.Ceiling(sorted.Length * percentile) - 1)];
}

internal static class PresentMon
{
    public const string Version = "2.6.1";
    public const string ExecutableName = "PresentMon-2.6.1-x64.exe";
    public const string Sha256 = "809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a";

    public static async Task<FrameCapture> CaptureAsync(GameProcess game, int seconds, string rawPath, CancellationToken token)
    {
        using var executable = await PresentMonExecutable.OpenAsync(token);
        using var target = game.OpenMatchingProcess();
        token.ThrowIfCancellationRequested();
        string session = $"Necromancer-{Guid.NewGuid():N}";
        using var process = new Process
        {
            StartInfo = executable.Prepare("--session_name", session, "--process_id", game.Pid.ToString(CultureInfo.InvariantCulture),
                "--v2_metrics", "--qpc_time", "--output_file", rawPath, "--timed",
                seconds.ToString(CultureInfo.InvariantCulture), "--terminate_after_timed",
                "--terminate_on_proc_exit", "--no_console_stats", "--no_track_input")
        };
        process.StartInfo.RedirectStandardError = true;
        long start = Stopwatch.GetTimestamp();
        if (!process.Start()) return Frames.Empty("PresentMon could not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        var errors = ReadTraceErrorsAsync(process.StandardError, timeout.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds + 12));
        string errorText;
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            errorText = await errors;
        }
        catch (OperationCanceledException)
        {
            await EndSessionAsync(executable, session, process);
            try { await errors; }
            catch (OperationCanceledException) { }
            if (token.IsCancellationRequested) throw;
            return Frames.Empty("PresentMon did not finish within the allotted time.");
        }

        long end = Stopwatch.GetTimestamp();
        if (process.ExitCode != 0) return FailedCapture(process.ExitCode, errorText);
        if (target.HasExited)
            return Frames.Empty("The selected game process ended before its capture could be confirmed.");
        return Frames.Read(rawPath, game.Pid, start, end, Stopwatch.Frequency);
    }

    internal static FrameCapture FailedCapture(int code, string stderr)
    {
        // Read the failure line from the pinned console. Exit code 6 is shared by several ETW errors.
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string? detail = lines.FirstOrDefault(line => line.StartsWith("error:", StringComparison.OrdinalIgnoreCase));
        if (code == 6 && detail?.Contains("failed to start trace session: access denied", StringComparison.OrdinalIgnoreCase) == true)
            return new([], 0, 0, 0, "Windows denied access to the frame trace.", FrameIssue.TraceAccessDenied, detail);
        if (code == 6 && detail?.Contains("already running", StringComparison.OrdinalIgnoreCase) == true)
            return new([], 0, 0, 0, "PresentMon reported a trace session conflict.", FrameIssue.TraceSessionConflict, detail);
        return new([], 0, 0, 0, code == 6
            ? "PresentMon could not start the Windows frame trace (exit 6)."
            : $"PresentMon exited with code {code}.",
            code == 6 ? FrameIssue.TraceStartupFailed : FrameIssue.PresentMonFailed, detail);
    }

    private static async Task<string> ReadTraceErrorsAsync(StreamReader reader, CancellationToken token)
    {
        const int limit = 8192;
        var retained = new System.Text.StringBuilder();
        var buffer = new char[1024];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token)) != 0)
            if (retained.Length < limit) retained.Append(buffer, 0, Math.Min(read, limit - retained.Length));
        return retained.ToString();
    }

    private static async Task EndSessionAsync(PresentMonExecutable executable, string session, Process process)
    {
        try
        {
            if (process.HasExited) return;
            using var stop = Process.Start(executable.Prepare("--session_name", session, "--terminate_existing_session"));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            if (stop is not null) await stop.WaitForExitAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
        }
    }

    internal static async Task<bool> ProbeAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var executable = await PresentMonExecutable.OpenAsync(timeout.Token);
        var info = executable.Prepare("--help");
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        using var process = Process.Start(info) ?? throw new InvalidOperationException("PresentMon did not start.");
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            string help = (await output) + (await errors);
            return new[] { "--qpc_time", "--v2_metrics", "--process_id", "--timed",
                "--terminate_after_timed", "--session_name", "--terminate_existing_session" }
                .All(flag => help.Contains(flag, StringComparison.Ordinal));
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync();
            }
            throw;
        }
    }
}

internal sealed record GameProcess(int Pid, string Name, long StartUtcTicks)
{
    public override string ToString() => $"{Name} (PID {Pid})";

    public Process OpenMatchingProcess()
    {
        var process = Process.GetProcessById(Pid);
        try
        {
            if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != StartUtcTicks ||
                !string.Equals(Name, process.ProcessName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The selected process ended or changed. Refresh the list and select it again.");
            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }
}
