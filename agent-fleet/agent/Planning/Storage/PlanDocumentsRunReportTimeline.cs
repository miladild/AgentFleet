using System.Text;

namespace AgentFleet;

/// <summary>
/// The run report's timeline: every run-log event in order, with its step, attempt, ladder position and measured time.
/// </summary>
internal static partial class PlanDocuments
{
    private static void AppendReportTimeline(StringBuilder text, IReadOnlyList<PlanRunEvent> events)
    {
        text.AppendLine();
        text.AppendLine("## Timeline");
        if (events.Count == 0)
        {
            text.AppendLine("Nothing recorded yet.");
        }

        foreach (PlanRunEvent e in events)
        {
            AppendTimelineEntry(text, e);
        }
    }

    private static void AppendTimelineEntry(StringBuilder text, PlanRunEvent e)
    {
        string ladder = e.Rung is null ? string.Empty : $", rung {e.Rung}{(e.Round is null ? string.Empty : $" round {e.Round}")}";
        string where = e.StepId is null ? string.Empty : $" step {e.StepId}{(e.Attempt is null ? string.Empty : $" attempt {e.Attempt}")}{ladder}";
        string via = string.Join(", ", new[] { e.Tier, e.ModelNode ?? e.Node, e.WorkspaceNode is null ? null : $"workspace {e.WorkspaceNode}" }.Where(part => !string.IsNullOrEmpty(part)));
        text.AppendLine($"- {Local(e.AtUtc)}{where}: {e.Kind.Replace('-', ' ')}{(via.Length > 0 ? $" ({via})" : string.Empty)}");
        if (e.Kind == RunEventKind.FilesChanged)
        {
            text.AppendLine("  > listed above");
        }
        else if (!string.IsNullOrWhiteSpace(e.Detail))
        {
            text.AppendLine($"  > {e.Detail.ReplaceLineEndings(" ")}");
        }

        if (e.CheckBefore is not null || e.CheckAfter is not null)
        {
            text.AppendLine($"  > check: `{e.CheckBefore}` -> `{e.CheckAfter}`");
        }

        // The outcome class and the time a check took, only on the events that recorded them (older events have neither).
        if (e.OutcomeClass is not null || e.Seconds is not null)
        {
            var measured = new List<string>();
            if (e.OutcomeClass is not null)
            {
                measured.Add($"outcome {e.OutcomeClass}");
            }

            if (e.Seconds is { } seconds)
            {
                string shown = seconds.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                measured.Add($"took {shown} s");
            }

            text.AppendLine($"  > {string.Join(", ", measured)}");
        }
    }
}
