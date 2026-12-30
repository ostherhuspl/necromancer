using System.ComponentModel;
using System.Text;
using System.Text.Json;

internal sealed record RepairReview(RepairPlan[] Changes, string[] Notes);
internal sealed record RepairOutcome(RepairKind Kind, RepairEntry? Confirmed, string? Error);

internal static class Results
{
    internal static bool ExpectedRepairError(Exception error) =>
        error is IOException or InvalidDataException or Win32Exception or InvalidOperationException or
        JsonException or ArgumentException or UnauthorizedAccessException;

    internal static RepairReview Review(CaptureReport report, Repairs repairs)
    {
        if (report.Partial || (report.SampleCount == 0 && report.FrameStats is null))
            return new([], ["Complete a capture before reviewing recommended changes."]);

        var changes = new List<RepairPlan>();
        var notes = new List<string>();
        foreach (var kind in Enum.GetValues<RepairKind>())
        {
            if (kind == RepairKind.NormalPriority && report.Request.Game is null) continue;
            try
            {
                if (repairs.ReadEntry(kind) is { State: RepairState.Pending or RepairState.Applied })
                    notes.Add($"{Name(kind)} has a recovery record. Review it in Repairs.");
                else if (repairs.Suggest(kind, report.Request.Game) is { } plan)
                    changes.Add(plan);
            }
            catch (Exception ex) when (ExpectedRepairError(ex))
            {
                notes.Add($"{Name(kind)} could not be checked. {ex.Message}");
            }
        }
        return new(changes.ToArray(), notes.ToArray());
    }

    internal static IReadOnlyList<RepairOutcome> Apply(RepairReview review, Repairs repairs, bool consent)
    {
        if (!consent) return [];
        var outcomes = new List<RepairOutcome>();
        foreach (var plan in review.Changes)
        {
            try { outcomes.Add(new(plan.Kind, repairs.Apply(plan, consent: true), null)); }
            catch (Exception ex) when (ExpectedRepairError(ex))
            {
                outcomes.Add(new(plan.Kind, null, ex.Message));
            }
        }
        return outcomes;
    }

    internal static string Summary(CaptureReport report, RepairReview review)
    {
        var summary = new StringBuilder();
        if (report.HighRamWithReads >= 3)
        {
            summary.AppendLine($"Memory pressure observed in {report.HighRamWithReads} of {report.SampleCount} hardware samples. RAM peaked at {report.RamPeak:F1}%.");
            summary.AppendLine("For a repeat test, close one unnecessary app you recognize. The process snapshot below shows the largest private memory allocations.");
        }

        if (report.FrameIssue == FrameIssue.TraceAccessDenied)
            summary.AppendLine("Windows denied the frame trace. Retry with administrator approval to measure game frames.");
        else if (report.FrameIssue is FrameIssue.TraceSessionConflict or FrameIssue.TraceStartupFailed or FrameIssue.PresentMonFailed)
            summary.AppendLine(report.FrameStatus + " Retry the test to check whether the trace starts.");
        else if (report.FrameStats is { } frames)
            summary.AppendLine($"Displayed FPS {frames.DisplayFps:F1}   1% low {frames.OnePercentLow:F1}   P99 frame time {frames.P99Ms:F1} ms");
        else
            summary.AppendLine(report.FrameStatus);

        summary.AppendLine(review.Changes.Length > 0
            ? $"{review.Changes.Length} reversible Windows change(s) available for review."
            : "No supported Windows changes are available for this capture.");
        foreach (string note in review.Notes) summary.AppendLine(note);
        return summary.ToString().TrimEnd();
    }

    internal static string Name(RepairKind kind) => kind == RepairKind.BalancedPlan ? "Power plan" : "Game priority";
}
