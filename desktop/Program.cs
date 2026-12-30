using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Security.Principal;
using System.Text.Json;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var form = new MonitorForm();
        if (args is ["--smoke-test"])
        {
            form.Shown += async (_, _) =>
            {
                try
                {
                    await Task.Yield();
                    if (!form.CheckPickerStartup()) throw new InvalidOperationException("The startup controls did not pass.");
                    if (!form.HasLicenseNotices()) throw new InvalidOperationException("The build is missing its license notices.");
                    if (!await PresentMon.ProbeAsync()) throw new InvalidOperationException("Bundled PresentMon help did not pass.");
                    if (!await form.CheckCaptureWorkflowAsync()) throw new InvalidOperationException("The capture did not automatically show its results.");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex);
                    Environment.ExitCode = 2;
                }
                finally { form.Close(); }
            };
        }
        else if (args is ["--retry-frame-test", var savedRequest])
        {
            form.Shown += async (_, _) => await form.ResumeFrameTestAsync(savedRequest);
        }
        Application.Run(form);
    }
}

internal sealed class MonitorForm : Form
{
    private static readonly Color Canvas = SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(21, 21, 30);
    private static readonly Color Surface = SystemInformation.HighContrast ? SystemColors.Window : Color.FromArgb(34, 34, 47);
    private static readonly Color Ink = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(239, 238, 250);
    private static readonly Color Accent = SystemInformation.HighContrast ? SystemColors.HotTrack : Color.FromArgb(203, 181, 255);
    private static readonly Color Blue = SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(135, 206, 242);
    private static readonly Color Border = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(83, 78, 105);
    private readonly ComboBox modes = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 235, AccessibleName = "Capture mode" };
    private readonly ComboBox games = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 370,
        DropDownWidth = 540, AccessibleName = "Game window" };
    private readonly CheckBox background = new() { Text = "Show background processes", AutoSize = true,
        Margin = new Padding(6, 9, 10, 4) };
    private readonly System.Windows.Forms.Timer targetTimer = new() { Interval = 1000 };
    private readonly Button pickWindow = ActionButton("&Pick active window");
    private readonly Label targetHelp = LabelText("", 10);
    private int pickSeconds;
    private GameWindow? SelectedWindow => games.SelectedItem as GameWindow;
    private readonly NumericUpDown seconds = new() { Minimum = 15, Maximum = 300, Value = 60, Width = 74, AccessibleName = "Capture seconds" };
    private readonly TextBox scenario = new() { Width = 310, MaxLength = 100, PlaceholderText = "Optional: scene, settings and route", AccessibleName = "Workload label" };
    private readonly Button start = ActionButton("&Start capture", primary: true);
    private readonly Button stop = ActionButton("S&top capture");
    private readonly Button openReport = ActionButton("&Open capture folder");
    private readonly Button saveLocation = ActionButton("Sa&ve location");
    private string captureRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Necromancer", "Captures");
    private readonly Button refresh = ActionButton("&Refresh windows");
    private readonly Label metric = LabelText("Start a capture to see live hardware readings.", 15);
    private readonly Label status = LabelText("Captures are saved locally.", 10);
    private readonly Label detail = LabelText("CPU (purple)   RAM (blue)   Last 120 seconds", 10);
    private readonly ListView adapters = new() { Dock = DockStyle.Fill, View = View.Details,
        FullRowSelect = true, AccessibleName = "Per-adapter GPU telemetry", HeaderStyle = ColumnHeaderStyle.Nonclickable,
        BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.None };
    private readonly Panel graph = new() { Dock = DockStyle.Fill, BackColor = Surface, AccessibleName = "CPU and RAM history" };
    private readonly TextBox report = Readout("Capture observations and their evidence will appear here.");
    private readonly TextBox resultSummary = Readout("Run a capture to see findings and available fixes here.");
    private readonly Button applyFixes = ActionButton("&Review and apply fixes", primary: true);
    private readonly Button retryFrames = ActionButton("Repeat test");
    private readonly Button taskManager = ActionButton("Open Task Manager");
    private readonly TabControl tabs = new() { Dock = DockStyle.Fill, AccessibleName = "Workspace" };
    private TabPage resultsTab = null!;
    private RepairReview repairReview = new([], []);
    private string repairOutcome = "";
    private readonly TextBox benchmark = Readout("Capture a matched pair to compare display FPS, 1% lows, and P99 frame time.");
    private readonly TextBox repairStatus = Readout("Repairs are optional. Review each change and its rollback before giving consent.");
    private readonly Label baselineLabel = LabelText("Baseline: none selected", 11);
    private readonly Label followupLabel = LabelText("Follow-up: none selected", 11);
    private readonly Repairs repairs = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Necromancer", "Recovery"), new WindowsRepairBackend());
    private readonly Button power = ActionButton("Review Power saver repair");
    private readonly Button priority = ActionButton("Review game priority repair");
    private readonly Button undoPower = ActionButton("Restore power plan");
    private readonly Button undoPriority = ActionButton("Restore game priority");
    private readonly Button keepPower = ActionButton("Close power plan journal");
    private readonly Button keepPriority = ActionButton("Close game priority journal");
    private readonly Queue<HardwareSample> history = new();
    private BenchmarkRun? baseline, followup;
    private SessionResult? last;
    private CancellationTokenSource? active;
    private bool closeAfterCapture;

    public MonitorForm()
    {
        Text = "Necromancer";
        MinimumSize = new Size(800, 700);
        ClientSize = new Size(1160, 800);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Canvas;
        ForeColor = Ink;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;

        modes.Items.AddRange(["Hardware only", "Frames and hardware", "Frames only"]);
        modes.SelectedIndex = 0;
        stop.Enabled = openReport.Enabled = false;
        foreach (var column in new[] { ("Adapter / Windows LUID", 330), ("Engine", 95), ("Dedicated used / capacity", 185),
            ("Shared used", 115), ("WDDM temperature", 150) })
            adapters.Columns.Add(column.Item1, column.Item2);
        graph.Paint += (_, e) => DrawGraph(e.Graphics);

        var root = Grid(2);
        root.Padding = new Padding(20, 12, 20, 14);
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = Flow();
        var title = LabelText("Necromancer", 25, FontStyle.Bold);
        title.ForeColor = Accent;
        heading.Controls.Add(title);
        heading.Controls.Add(LabelText($"Windows performance diagnostics  |  {Session.Version}", 11));
        root.Controls.Add(heading);
        tabs.TabPages.Add(Tab("Capture", CapturePage()));
        resultsTab = Tab("Results", ResultsPage());
        tabs.TabPages.Add(resultsTab);
        tabs.TabPages.Add(Tab("Benchmark", BenchmarkPage()));
        tabs.TabPages.Add(Tab("Repairs", RepairPage()));
        tabs.TabPages.Add(Tab("Privacy", PrivacyPageWithAnalyzer()));
        root.Controls.Add(tabs);
        Controls.Add(root);
        AcceptButton = start;

        modes.SelectedIndexChanged += (_, _) => SetBusy(active is not null);
        games.SelectedIndexChanged += (_, _) => SetBusy(active is not null);
        background.CheckedChanged += (_, _) => RefreshGames();
        pickWindow.Click += (_, _) => ToggleWindowPick();
        targetTimer.Tick += (_, _) => CountDownWindowPick();
        FormClosed += (_, _) => targetTimer.Dispose();
        start.Click += async (_, _) => await StartAsync();
        stop.Click += (_, _) => { stop.Enabled = false; active?.Cancel(); status.Text = "Finishing the local capture..."; };
        refresh.Click += (_, _) => RefreshGames();
        openReport.Click += (_, _) => { if (last is not null) ShellOpen(last.Directory, status); };
        saveLocation.Click += (_, _) => ChooseCaptureLocation();
        applyFixes.Click += (_, _) => ApplyRecommendedFixes();
        retryFrames.Click += async (_, _) => await RepeatTestAsync();
        taskManager.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "Taskmgr.exe"))
                { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (Results.ExpectedRepairError(ex)) { resultSummary.AppendText(Environment.NewLine + ex.Message); }
        };
        FormClosing += (_, e) =>
        {
            if (active is null) return;
            e.Cancel = true;
            closeAfterCapture = true;
            active.Cancel();
        };
        RefreshGames();
    }

    internal bool CheckPickerStartup()
    {
        if (!start.Enabled || AcceptButton != start) return false;
        modes.SelectedIndex = (int)CaptureMode.Combined;
        if (start.Enabled || background.Checked || SelectedWindow is not null || !pickWindow.Enabled) return false;
        pickWindow.PerformClick();
        if (pickSeconds != 5 || start.Enabled || games.Enabled) return false;
        pickWindow.PerformClick();
        return pickSeconds == 0 && !start.Enabled && games.Enabled;
    }

    internal async Task<bool> CheckCaptureWorkflowAsync()
    {
        var folder = Directory.CreateTempSubdirectory("necromancer-ui-test-");
        try
        {
            captureRoot = folder.FullName;
            await StartAsync(new CaptureRequest(CaptureMode.Hardware, null, 2, "Windows smoke test", PowerLine()));
            return last?.Report.SampleCount >= 2 && tabs.SelectedTab == resultsTab &&
                report.Text.Contains("Evidence", StringComparison.Ordinal) &&
                Directory.GetFiles(folder.FullName, "report.json", SearchOption.AllDirectories).Length == 1;
        }
        finally { folder.Delete(recursive: true); }
    }

    private Control CapturePage()
    {
        var layout = Grid(9);
        for (int row = 0; row < 5; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 51));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 49));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(Flow(LabelText("Mode", 10), modes, LabelText("Seconds", 10), seconds,
            LabelText("Benchmark label", 10), scenario));
        layout.Controls.Add(Flow(LabelText("Game window", 10), games, pickWindow, refresh));
        layout.Controls.Add(targetHelp);
        layout.Controls.Add(Flow(start, stop, openReport, saveLocation, background));
        layout.Controls.Add(metric);
        layout.Controls.Add(graph);
        layout.Controls.Add(detail);
        layout.Controls.Add(adapters);
        layout.Controls.Add(status);
        return layout;
    }

    private Control ResultsPage()
    {
        var layout = Grid(3);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 166));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(Flow(applyFixes, retryFrames, taskManager));
        layout.Controls.Add(resultSummary);
        layout.Controls.Add(report);
        return layout;
    }

    private void ShowResults(SessionResult result)
    {
        last = result;
        repairOutcome = "";
        repairReview = Results.Review(result.Report, repairs);
        report.Text = result.Text.ReplaceLineEndings();
        RefreshResultSummary();
        tabs.SelectedTab = resultsTab;
    }

    private void RefreshResultSummary()
    {
        if (last is null) return;
        resultSummary.Text = (Results.Summary(last.Report, repairReview) +
            (repairOutcome.Length == 0 ? "" : Environment.NewLine + Environment.NewLine + repairOutcome)).ReplaceLineEndings();
        retryFrames.Text = last.Report.FrameIssue == FrameIssue.TraceAccessDenied ? "Retry with Windows permission" : "Repeat test";
        SetBusy(active is not null);
    }

    private void ApplyRecommendedFixes()
    {
        if (last is null || active is not null) return;
        repairReview = Results.Review(last.Report, repairs);
        if (repairReview.Changes.Length == 0) { RefreshResultSummary(); return; }
        string preview = string.Join(Environment.NewLine, repairReview.Changes.Select(plan =>
            $"{Results.Name(plan.Kind)}: {Setting(plan, plan.Original)} → {Setting(plan, plan.Proposed)}"));
        const string consequences = "Balanced can increase power use and heat. Game priority changes affect only the recorded process. Restore controls are available in Repairs.";
        if (!ConfirmChange(preview + Environment.NewLine + Environment.NewLine + consequences, "Apply available fixes")) return;
        var outcomes = Results.Apply(repairReview, repairs, consent: true);
        repairOutcome = string.Join(Environment.NewLine, outcomes.Select(outcome => outcome.Confirmed is null
            ? $"{Results.Name(outcome.Kind)} could not be confirmed. {outcome.Error}"
            : $"{Results.Name(outcome.Kind)} applied and verified. Use Repairs to restore it."));
        repairStatus.Text = repairOutcome.ReplaceLineEndings();
        repairReview = Results.Review(last.Report, repairs);
        RefreshResultSummary();
    }

    private async Task RepeatTestAsync()
    {
        if (last is null || active is not null) return;
        var request = last.Report.Request;
        if (last.Report.FrameIssue != FrameIssue.TraceAccessDenied)
        {
            await StartAsync(request, last.Benchmark);
            return;
        }

        using var identity = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            resultSummary.AppendText(Environment.NewLine + "Windows denied the trace even with admin privileges. Check your Windows policy before trying again.");
            return;
        }

        if (!ConfirmChange("Windows blocked the frame trace. Open a separate Necromancer window with administrator approval for a repeat test? Windows will ask for approval. The test will save in the default local capture folder.", "Retry the frame test"))
            return;
        try
        {
            using var runningGame = request.Game?.OpenMatchingProcess();
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
            info.ArgumentList.Add("--retry-frame-test");
            info.ArgumentList.Add(JsonSerializer.Serialize(request, Session.Json));
            using var retry = Process.Start(info);
            resultSummary.AppendText(Environment.NewLine + "Review the repeat test in the new Necromancer window.");
        }
        catch (Exception ex) when (Results.ExpectedRepairError(ex))
        {
            resultSummary.AppendText(Environment.NewLine + "The repeat test did not start. " + ex.Message);
        }
    }

    internal async Task ResumeFrameTestAsync(string savedRequest)
    {
        try
        {
            var request = JsonSerializer.Deserialize<CaptureRequest>(savedRequest, Session.Json);
            if (request is not { Mode: CaptureMode.Combined or CaptureMode.FramesOnly, Game: not null,
                Seconds: >= 15 and <= 300, Scenario.Length: <= 100 })
                throw new InvalidDataException("The repeat test settings are invalid.");
            using var target = request.Game.OpenMatchingProcess();
            await StartAsync(request);
        }
        catch (Exception ex) when (Results.ExpectedRepairError(ex))
        {
            status.Text = "The repeat test could not start. " + ex.Message;
        }
    }

    private bool ConfirmChange(string message, string title) => MessageBox.Show(this, message, title,
        MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    private Control BenchmarkPage()
    {
        var layout = Grid(5);
        for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(LabelText("Repeat the same route, scene and settings. Enter the same workload label for each capture.", 11));
        layout.Controls.Add(Flow(baselineLabel, Command("Use latest as baseline", () => AssignRun(true, false)),
            Command("Load baseline", () => AssignRun(true, true))));
        layout.Controls.Add(Flow(followupLabel, Command("Use latest as follow-up", () => AssignRun(false, false)),
            Command("Load follow-up", () => AssignRun(false, true))));
        layout.Controls.Add(Flow(Command("Save comparison", SaveComparison),
            LabelText("Use Frames only versus Frames and hardware to measure collector overhead.", 10)));
        layout.Controls.Add(benchmark);
        return layout;
    }

    private Control RepairPage()
    {
        var layout = Grid(4);
        for (int i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(LabelText("Capture a baseline before applying a repair. Repeat it afterwards to measure the effect.", 11));
        layout.Controls.Add(Flow(power, undoPower, keepPower));
        layout.Controls.Add(Flow(priority, undoPriority, keepPriority));
        layout.Controls.Add(repairStatus);
        power.Click += (_, _) => RepairAction(RepairKind.BalancedPlan, "apply");
        priority.Click += (_, _) => RepairAction(RepairKind.NormalPriority, "apply");
        undoPower.Click += (_, _) => RepairAction(RepairKind.BalancedPlan, "restore");
        undoPriority.Click += (_, _) => RepairAction(RepairKind.NormalPriority, "restore");
        keepPower.Click += (_, _) => RepairAction(RepairKind.BalancedPlan, "close");
        keepPriority.Click += (_, _) => RepairAction(RepairKind.NormalPriority, "close");
        return layout;
    }

    private Control PrivacyPage()
    {
        return Readout("""
            Necromancer runs locally. It does not send captures, diagnostics or repair data to a service.

            Captures can include game and process names, hardware models and adapter identifiers, timestamps,
            workload labels, performance counters and frame durations. Reports and CSV files stay in the folder
            you choose, or in your local app data when you use the default. Review them before sharing
            and delete the capture folder to remove its files.

            Recovery records contain the original and requested setting, the consent time and, for a priority
            change, the process ID and start time. Restore an active repair before deleting its recovery record.
            The recovery folder is Necromancer\Recovery in your local application data. Windows can virtualize
            that location for a packaged installation.

            Window titles are used only to help select a running process and are never saved in a capture.

            Frame captures launch the bundled PresentMon console and use Windows ETW. The standalone
            build extracts a temporary copy when needed and normally removes it when capture ends. The app
            can offer to start a separate administrator-approved test after Windows denies a trace.
            The app does not change Windows tracing permissions. A separate browser action opens the web analyzer.

            Use View third-party licenses to read the bundled license notices.
            """);
    }

    private async Task StartAsync(CaptureRequest? repeat = null, BenchmarkRun? compareWith = null)
    {
        var mode = repeat?.Mode ?? (CaptureMode)modes.SelectedIndex;
        var game = repeat?.Game ?? SelectedWindow?.Process;
        if (mode != CaptureMode.Hardware && game is null)
        {
            status.Text = "Choose the game window before starting a frame capture.";
            return;
        }

        string? destination = null;
        try
        {
            if (mode != CaptureMode.Hardware)
            {
                using var process = game!.OpenMatchingProcess();
            }
            if (repeat is not null)
            {
                modes.SelectedIndex = (int)repeat.Mode;
                seconds.Value = Math.Clamp(repeat.Seconds, seconds.Minimum, seconds.Maximum);
                scenario.Text = repeat.Scenario;
                if (game is not null && SelectedWindow?.Process != game)
                    RefreshGames(new GameWindow(game, game.Name));
            }
            tabs.SelectedIndex = 0;
            string suffix = Guid.NewGuid().ToString("N")[..12];
            destination = Directory.CreateDirectory(Path.Combine(captureRoot,
                $"Necromancer-{DateTime.Now:yyyyMMdd-HHmmss}-{suffix}")).FullName;
            history.Clear();
            adapters.Items.Clear();
            graph.Invalidate();
            report.Text = "Capturing...";
            metric.Text = mode == CaptureMode.FramesOnly ? "Hardware collector is off" : "Waiting for the first hardware sample";
            var request = new CaptureRequest(mode, mode == CaptureMode.Hardware ? null : game,
                repeat?.Seconds ?? (int)seconds.Value, scenario.Text.Trim(), PowerLine());
            active = new CancellationTokenSource();
            var token = active.Token;
            var progress = new Progress<SessionProgress>(UpdateCapture);
            SetBusy(true);
            status.Text = $"Recording locally for {request.Seconds} seconds...";
            var result = await Task.Run(() => Session.RunAsync(destination, request, progress, PowerLine, token));
            File.WriteAllText(Path.Combine(destination, "benchmark-run.json"), JsonSerializer.Serialize(result.Benchmark, Session.Json));
            ShowResults(result);
            if (compareWith?.Stats is not null && result.Benchmark.Stats is not null)
            {
                string label = string.IsNullOrWhiteSpace(compareWith.Scenario) ? "Repeated test" : compareWith.Scenario;
                baseline = compareWith with { Scenario = label };
                followup = result.Benchmark with { Scenario = label };
                baselineLabel.Text = $"Baseline: {baseline.Process} | {baseline.Seconds} s";
                followupLabel.Text = $"Follow-up: {followup.Process} | {followup.Seconds} s";
                benchmark.Text = RenderComparison();
                if (Diagnostics.Compare(baseline, followup).Comparable)
                    resultSummary.AppendText(Environment.NewLine + "The before and after comparison is ready in Benchmark.");
            }
            status.Text = result.Partial ? "Partial capture saved." : "Capture saved. See Results for the findings.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
        {
            status.Text = "Capture could not finish. " + ex.Message;
            report.Text = destination is null ? status.Text : status.Text + Environment.NewLine + destination;
        }
        finally
        {
            active?.Dispose();
            active = null;
            SetBusy(false);
            if (closeAfterCapture) Close();
        }
    }

    private void UpdateCapture(SessionProgress progress)
    {
        if (active is null || active.IsCancellationRequested || progress.Hardware is not { } sample) return;
        history.Enqueue(sample);
        while (history.TryPeek(out var oldest) && Stopwatch.GetElapsedTime(oldest.Qpc, sample.Qpc).TotalSeconds > 120)
            history.Dequeue();
        graph.Invalidate();
        metric.Text = $"CPU {Format(sample.Cpu, "%")}    RAM {Format(sample.Ram, "%")}    Disk {Format(sample.Counters.Disk, "%")}";
        detail.Text = $"CPU (purple)   RAM (blue)   Last 120 seconds   |   Collector {Format(sample.CollectorCpu, "%")} CPU, {Format(sample.CollectorMiB, " MiB")}";
        status.Text = $"Recording locally  |  {progress.Samples} hardware samples  |  {progress.Seconds:F0} s";
        adapters.BeginUpdate();
        try
        {
            // Keep selection and scroll position stable while the adapters remain the same.
            if (adapters.Items.Count != sample.Gpus.Length ||
                sample.Gpus.Where((g, i) => (AdapterId?)adapters.Items[i].Tag != g.Info.Id).Any())
            {
                adapters.Items.Clear();
                foreach (var g in sample.Gpus)
                {
                    var item = new ListViewItem([$"{g.Info.Name} {g.Info.Id}", "", "", "", ""]) { Tag = g.Info.Id };
                    adapters.Items.Add(item);
                }
            }
            for (int i = 0; i < sample.Gpus.Length; i++)
            {
                var g = sample.Gpus[i];
                var item = adapters.Items[i];
                item.SubItems[1].Text = Format(g.Load?.EnginePercent, "%");
                item.SubItems[2].Text = $"{Format(g.Load?.DedicatedMiB, "")} / {Format(g.Info.DedicatedCapacityMiB, " MiB")}";
                item.SubItems[3].Text = Format(g.Load?.SharedMiB, " MiB");
                item.SubItems[4].Text = Format(g.TemperatureC, " C");
            }
        }
        finally { adapters.EndUpdate(); }
    }

    private void SetBusy(bool busy)
    {
        bool picking = pickSeconds > 0;
        bool needsGame = (CaptureMode)modes.SelectedIndex != CaptureMode.Hardware;
        modes.Enabled = scenario.Enabled = seconds.Enabled = saveLocation.Enabled = !busy && !picking;
        start.Enabled = !busy && !picking && (!needsGame || SelectedWindow is not null);
        games.Enabled = refresh.Enabled = background.Enabled = !busy && needsGame && !picking;
        pickWindow.Enabled = !busy && needsGame;
        pickWindow.Text = picking ? "&Cancel selection" : "&Pick active window";
        stop.Enabled = busy;
        openReport.Enabled = !busy && last is not null;
        applyFixes.Enabled = !busy && !picking && repairReview.Changes.Length > 0;
        retryFrames.Enabled = !busy && !picking && last is not null;
        taskManager.Visible = last?.Report.HighRamWithReads >= 3;
        taskManager.Enabled = !busy;
        foreach (var button in new[] { power, priority, undoPower, undoPriority, keepPower, keepPriority })
            button.Enabled = !busy && !picking;
        targetHelp.Text = picking ? $"Switch to the game and leave it active for {pickSeconds} s, then return here." :
            !needsGame ? "Hardware-only capture measures the whole PC." :
            SelectedWindow is { } choice ? $"Capture target: {choice.Process.Name}.exe (PID {choice.Process.Pid})" :
            games.Items.Count == 1 ? "Open your game, then refresh windows or pick the active window." :
            "Choose your game by window title, or pick the active window and switch to the game.";
    }

    private void RefreshGames(GameWindow? picked = null)
    {
        var prior = picked?.Process ?? SelectedWindow?.Process;
        var found = GameTargets.Discover(background.Checked);
        if (picked is not null)
        {
            // Prefer the actual foreground caption, including when a process has several windows.
            found = found.Where(choice => choice.Process != picked.Process).Prepend(picked).ToArray();
        }
        var choices = GameTargets.List(found, background.Checked);
        games.BeginUpdate();
        try
        {
            games.Items.Clear();
            games.Items.Add("Choose a game window");
            games.Items.AddRange(choices.Cast<object>().ToArray());
            games.SelectedIndex = GameTargets.SelectionIndex(choices, prior) + 1;
        }
        finally { games.EndUpdate(); }
        SetBusy(active is not null);
    }

    private void ToggleWindowPick()
    {
        if (pickSeconds > 0)
        {
            targetTimer.Stop();
            pickSeconds = 0;
            SetBusy(false);
            return;
        }

        // Clear any previous selection so a failed pick cannot silently reuse the old target.
        games.SelectedIndex = 0;
        pickSeconds = 5;
        SetBusy(false);
        targetTimer.Start();
    }

    private void CountDownWindowPick()
    {
        if (--pickSeconds > 0)
        {
            SetBusy(false);
            return;
        }

        targetTimer.Stop();
        var picked = GameTargets.Foreground();
        if (picked is not null)
        {
            RefreshGames(picked);
            return;
        }
        SetBusy(false);
        targetHelp.Text = "No game window was selected. Try again and leave the game active until the countdown ends.";
    }

    private void DrawGraph(Graphics graphics)
    {
        int height = graph.ClientSize.Height, width = graph.ClientSize.Width;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var grid = new Pen(Border);
        for (int i = 0; i <= 4; i++)
        {
            int y = i * (height - 1) / 4;
            graphics.DrawLine(grid, 38, y, width, y);
            TextRenderer.DrawText(graphics, (100 - i * 25).ToString(), Font,
                new Point(2, Math.Clamp(y - 8, 0, Math.Max(0, height - 19))), Ink);
        }
        var values = history.ToArray();
        if (values.Length < 2) return;
        Draw(s => s.Cpu, Accent);
        Draw(s => s.Ram, Blue);

        void Draw(Func<HardwareSample, double?> select, Color color)
        {
            using var pen = new Pen(color, 2);
            long start = values[^1].Qpc - 120 * Stopwatch.Frequency;
            PointF Point(HardwareSample sample, double percent) => new(
                38 + (float)((sample.Qpc - start) / (120d * Stopwatch.Frequency) * (width - 39)),
                (float)((100 - percent) * (height - 1) / 100));
            for (int i = 1; i < values.Length; i++)
                if (values[i].Interval <= 2 && select(values[i - 1]) is double previous && select(values[i]) is double next)
                    graphics.DrawLine(pen, Point(values[i - 1], previous), Point(values[i], next));
        }
    }

    private void AssignRun(bool before, bool load)
    {
        try
        {
            BenchmarkRun? run = last?.Benchmark;
            if (load)
            {
                using var dialog = new OpenFileDialog { Filter = "Benchmark run|benchmark-run.json|JSON file|*.json" };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                if (new FileInfo(dialog.FileName).Length > 16384) throw new InvalidDataException("This benchmark file is too large.");
                run = JsonSerializer.Deserialize<BenchmarkRun>(File.ReadAllText(dialog.FileName), Session.Json);
            }
            if (run is null) throw new InvalidOperationException("Capture or load a benchmark run first.");
            if (run.RunId == Guid.Empty || !Enum.IsDefined(run.Mode) || run.Seconds is < 15 or > 300 || run.Process is null || run.Scenario is null ||
                run.Stats is { } stats && (stats.DisplayFps <= 0 || stats.OnePercentLow <= 0 || stats.P99Ms <= 0 ||
                    stats.SpanSeconds <= 0 || stats.Coverage is < 0 or > 1))
                throw new InvalidDataException("The selected benchmark file is invalid.");
            string label = $"{run.Process} | {run.Mode} | {run.Seconds} s";
            if (before) { baseline = run; baselineLabel.Text = "Baseline: " + label; }
            else { followup = run; followupLabel.Text = "Follow-up: " + label; }
            benchmark.Text = RenderComparison();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or UnauthorizedAccessException)
        {
            benchmark.Text = ex.Message;
        }
    }

    private string RenderComparison()
    {
        if (baseline is null || followup is null) return "Choose both captures to compare.";
        var result = Diagnostics.Compare(baseline, followup);
        if (!result.Comparable) return result.Description;
        return $"""
            {result.Description}

            Game: {baseline.Process}
            Workload: {baseline.Scenario}
            Baseline: {baseline.Mode} | {baseline.Stats!.Count:N0} frames
            Follow-up: {followup.Mode} | {followup.Stats!.Count:N0} frames

            Display FPS: {baseline.Stats.DisplayFps:F2} to {followup.Stats.DisplayFps:F2} ({result.FpsPercent:+0.00;-0.00;0.00}%)
            1% low: {baseline.Stats.OnePercentLow:F2} to {followup.Stats.OnePercentLow:F2} ({result.OnePercentLowPercent:+0.00;-0.00;0.00}%)
            P99 frame time: {baseline.Stats.P99Ms:F2} to {followup.Stats.P99Ms:F2} ms ({result.P99Milliseconds:+0.00;-0.00;0.00} ms)
            """;
    }

    private void SaveComparison()
    {
        if (baseline is null || followup is null || !Diagnostics.Compare(baseline, followup).Comparable)
        {
            benchmark.Text = RenderComparison();
            return;
        }
        using var save = new SaveFileDialog { Filter = "Text report|*.txt", FileName = "Necromancer-benchmark.txt" };
        if (save.ShowDialog(this) != DialogResult.OK) return;
        try { File.WriteAllText(save.FileName, RenderComparison()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { benchmark.Text = ex.Message; }
    }

    private void RepairAction(RepairKind kind, string action)
    {
        try
        {
            if (action == "apply")
            {
                var plan = repairs.Preview(kind, SelectedWindow?.Process);
                var reason = kind == RepairKind.BalancedPlan
                    ? "This can increase power use and heat. Restore returns to Power saver."
                    : "This can change scheduling for the selected process until it exits. Restore returns to its recorded priority.";
                if (!Confirm($"Current: {Setting(plan, plan.Original)}\nChange to: {Setting(plan, plan.Proposed)}\n\n{reason}\n\nApply this change?")) return;
                var entry = repairs.Apply(plan, consent: true);
                repairStatus.Text = $"Windows confirmed {Setting(plan, plan.Proposed)}. Recovery record {entry.Id}.";
                return;
            }

            var existing = repairs.ReadEntry(kind);
            if (existing is not { State: RepairState.Pending or RepairState.Applied })
            {
                repairStatus.Text = "There is no active journal for this action.";
                return;
            }
            if (action == "restore")
            {
                if (!Confirm($"Restore {Setting(existing.Plan, existing.Plan.Original)}?")) return;
                repairs.Rollback(existing, consent: true);
                repairStatus.Text = "Windows confirmed the original setting.";
            }
            else
            {
                if (!Confirm("Close this recovery record and keep the current setting? This removes the in-app restore option for this record.")) return;
                repairs.Keep(existing, consent: true);
                repairStatus.Text = "Recovery record closed. The current setting was kept.";
            }
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or
            InvalidOperationException or JsonException or ArgumentException or UnauthorizedAccessException)
        {
            repairStatus.Text = ex.Message;
        }

        bool Confirm(string message) => MessageBox.Show(this, message, "Confirm Windows setting",
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
    }

    private static string Setting(RepairPlan plan, string value) =>
        plan.Kind == RepairKind.BalancedPlan ? value == Repairs.Saver ? "Power saver" : "Balanced" :
        $"{plan.Target}: {(value == Repairs.Idle ? "Idle" : value == Repairs.BelowNormal ? "Below normal" : "Normal")} priority";

    private static string PowerLine() => SystemInformation.PowerStatus.PowerLineStatus switch
    {
        PowerLineStatus.Online => "AC",
        PowerLineStatus.Offline => "Battery",
        _ => "Unknown"
    };

    private static string Format(double? value, string unit) => value.HasValue ? $"{value:F1}{unit}" : "Unavailable";

    private static void ShellOpen(string destination, Label label)
    {
        try { Process.Start(new ProcessStartInfo(destination) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { label.Text = ex.Message; }
    }

    private Control Command(string text, Action action)
    {
        var button = ActionButton(text);
        button.Click += (_, _) => action();
        return button;
    }

    private void ChooseCaptureLocation()
    {
        using var folder = new FolderBrowserDialog { Description = "Choose where to save future captures",
            UseDescriptionForTitle = true };
        if (Directory.Exists(captureRoot)) folder.SelectedPath = captureRoot;
        if (folder.ShowDialog(this) != DialogResult.OK) return;
        captureRoot = folder.SelectedPath;
        status.Text = $"Future captures will be saved in {captureRoot}.";
    }

    internal bool HasLicenseNotices()
    {
        using var notices = ReadLicenseNotices();
        return notices is { Length: > 0 };
    }

    private static Stream? ReadLicenseNotices() =>
        typeof(MonitorForm).Assembly.GetManifestResourceStream("Necromancer.RuntimeNotices");

    private void ShowLicenseNotices()
    {
        using var notices = ReadLicenseNotices();
        using var dialog = new Form { Text = "Third-party licenses", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(800, 570), MinimumSize = new Size(500, 300), BackColor = Canvas };
        using var reader = notices is null ? null : new StreamReader(notices);
        var text = Readout(reader?.ReadToEnd() ?? "License notices are available in the repository's packaging directory.");
        text.Dock = DockStyle.Fill;
        dialog.Controls.Add(text);
        dialog.ShowDialog(this);
    }

    private Control PrivacyPageWithAnalyzer()
    {
        var layout = Grid(2);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.Controls.Add(Flow(Command("View third-party licenses", ShowLicenseNotices),
            Command("Open web analyzer", () => ShellOpen("https://ostherhuspl.github.io/necromancer/", status))));
        layout.Controls.Add(PrivacyPage());
        return layout;
    }

    private static TableLayoutPanel Grid(int rows) => new() { Dock = DockStyle.Fill, AutoScroll = true,
        ColumnCount = 1, RowCount = rows, BackColor = Canvas, Padding = new Padding(14) };

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true,
            Margin = new Padding(0, 0, 0, 4) };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private static TabPage Tab(string text, Control content)
    {
        var tab = new TabPage(text) { BackColor = Canvas, ForeColor = Ink };
        content.Dock = DockStyle.Fill;
        tab.Controls.Add(content);
        return tab;
    }

    private static Label LabelText(string text, float size, FontStyle style = FontStyle.Regular) =>
        new() { Text = text, AutoSize = true, ForeColor = Ink, Font = new Font("Segoe UI", size, style),
            Margin = new Padding(4, 8, 12, 8) };

    private static Button ActionButton(string text, bool primary = false)
    {
        var button = new Button { Text = text, AutoSize = true, Padding = new Padding(8, 3, 8, 3),
            BackColor = primary && !SystemInformation.HighContrast ? Color.FromArgb(104, 76, 158) : Surface,
            ForeColor = Ink, FlatStyle = FlatStyle.Flat };
        button.FlatAppearance.BorderColor = Border;
        return button;
    }

    private static TextBox Readout(string text) => new() { Text = text, Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical, BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle,
        Font = new Font("Segoe UI", 11), Margin = new Padding(4) };
}
