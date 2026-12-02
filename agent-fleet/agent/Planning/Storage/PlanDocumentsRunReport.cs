using System.Text;

namespace AgentFleet;

/// <summary>
/// The run report: the morning-after view of a plan's run, from its header down to the repairs made along the way.
/// </summary>
internal static partial class PlanDocuments
{
    /// <summary>
    /// The morning-after view of a run: how it ended, what each step took, and the timeline. Times are
    /// shown in this machine's local time, which is the time the owner read the clock in.
    /// </summary>
    public static string ToReportMarkdown(PlanRecord plan)
    {
        var text = new StringBuilder();
        AppendReportHeader(text, plan);

        IReadOnlyList<PlanRunEvent> events = plan.Events ?? [];
        AppendReportTiming(text, plan, events);

        PlanStep[] stopped = plan.Steps.Where(step => step.IsStopped).ToArray();
        PlanStep[] waiting = plan.Steps.Where(step => step.Status == StepStatus.Pending && PlanGraph.Unmet(plan, step).Any(dependency => dependency.IsStopped)).ToArray();
        AppendReportSummary(text, plan, stopped, waiting);
        AppendWhereItStopped(text, plan, events, stopped, waiting);
        AppendFilesChangedSection(text, events);
        AppendChecksChangedByFleet(text, plan, events);
        AppendEnvironmentRepairs(text, events);
        AppendReportSteps(text, plan, events);
        AppendReportTimeline(text, events);

        return text.ToString().TrimEnd() + "\n";
    }

    private static void AppendReportHeader(StringBuilder text, PlanRecord plan)
    {
        text.AppendLine($"# Run report: {plan.Title}");
        text.AppendLine();
        text.AppendLine($"Status: **{plan.Status.Replace('-', ' ')}**. {PlanMarker.Marker(plan.Id)}");
        text.AppendLine($"Recovery scope: {(PlanRecoveryScope.AllowsHubRescue(plan.RecoveryScope) ? "hub model rescue allowed after worker failure" : "worker only")}");
        text.AppendLine($"A parked step is retried automatically: {(PlanAutoRetry.For(plan) is var retries and > 0 ? $"up to {retries} time{(retries == 1 ? string.Empty : "s")}" : "never")}");
        text.AppendLine($"Second opinion: {(PlanSecondOpinion.IsOn(plan) ? "a model that did not write the code reads each step before it is accepted" : "off")}");
        text.AppendLine($"Broken checks: {(PlanHealChecks.IsAuto(plan.HealChecks) ? "fixed automatically" : "the fleet asks first")}");
        if (plan.WorkingDirectory is not null)
        {
            text.AppendLine($"Working directory: `{plan.WorkingDirectory}`");
        }
    }

    private static void AppendReportTiming(StringBuilder text, PlanRecord plan, IReadOnlyList<PlanRunEvent> events)
    {
        DateTimeOffset? started = plan.ApprovedUtc ?? events.FirstOrDefault()?.AtUtc;
        if (started is not null)
        {
            DateTimeOffset end = plan.Status is PlanStatus.Done or PlanStatus.Blocked or PlanStatus.Rejected
                ? plan.UpdatedUtc
                : DateTimeOffset.UtcNow;
            text.AppendLine($"Started {Local(started.Value)}, {(plan.Status is PlanStatus.Running or PlanStatus.Approved ? "running for" : "took")} {Duration(end - started.Value)}.");
        }

        if (plan.RunDeadlineUtc is { } deadline)
        {
            text.AppendLine($"Run deadline {Local(deadline)}.");
        }
    }

    private static void AppendReportSummary(StringBuilder text, PlanRecord plan, PlanStep[] stopped, PlanStep[] waiting)
    {
        int done = plan.Steps.Count(step => step.IsDone);
        text.AppendLine($"{done} of {plan.Steps.Count} steps done" +
                        (stopped.Length > 0 ? $", {stopped.Length} parked or stopped" : string.Empty) +
                        (waiting.Length > 0 ? $", {waiting.Length} waiting for them" : string.Empty) +
                        $", {plan.Steps.Sum(step => step.Attempts)} attempt(s) in all.");
    }

    private static void AppendWhereItStopped(StringBuilder text, PlanRecord plan, IReadOnlyList<PlanRunEvent> events, PlanStep[] stopped, PlanStep[] waiting)
    {
        PlanStep? blocked = stopped.FirstOrDefault();
        if (plan.Status != PlanStatus.Blocked || blocked is null)
        {
            return;
        }

        text.AppendLine();
        text.AppendLine("## Where it stopped");
        AppendStoppedSteps(text, events, stopped);
        AppendLastFailingCheck(text, events, blocked);
        AppendNextSteps(text, stopped, waiting);
    }

    private static void AppendStoppedSteps(StringBuilder text, IReadOnlyList<PlanRunEvent> events, PlanStep[] stopped)
    {
        foreach (PlanStep stoppedStep in stopped)
        {
            PlanRunEvent? parkedEvent = events.LastOrDefault(e => e.StepId == stoppedStep.Id && e.Kind == RunEventKind.StepParked);
            text.AppendLine($"Step {stoppedStep.Id}, {stoppedStep.Title}: {stoppedStep.Note}" +
                            (parkedEvent?.FailureSignature is { Length: > 0 } cause ? $" (cause: {cause})" : string.Empty));
        }
    }

    private static void AppendLastFailingCheck(StringBuilder text, IReadOnlyList<PlanRunEvent> events, PlanStep blocked)
    {
        PlanRunEvent? lastCheck = events.LastOrDefault(e => e.StepId == blocked.Id &&
            (e.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed or RunEventKind.RunDeadlineExceeded));
        if (lastCheck is not null)
        {
            text.AppendLine();
            text.AppendLine($"Last failing check output (step {blocked.Id}):");
            text.AppendLine("```");
            text.AppendLine(lastCheck.Detail);
            text.AppendLine("```");
        }
    }

    private static void AppendNextSteps(StringBuilder text, PlanStep[] stopped, PlanStep[] waiting)
    {
        text.AppendLine();
        text.AppendLine("## What to do next");
        foreach (PlanStep stoppedStep in stopped)
        {
            text.AppendLine(stoppedStep.Status == StepStatus.Parked
                ? $"- Step {stoppedStep.Id} ({stoppedStep.Title}) is parked: fix the cause and retry it (a fresh repair ladder), or skip it to count it as done without its check."
                : $"- Step {stoppedStep.Id} ({stoppedStep.Title}) stopped the run and needs a look at the project first; then approve the plan again, or skip it.");
        }

        if (waiting.Length > 0)
        {
            text.AppendLine(waiting.Length == 1
                ? $"- Step {waiting[0].Id} was not run: it starts by itself once what it waits for is done or skipped."
                : $"- Steps {string.Join(", ", waiting.Select(step => step.Id))} were not run: they start by themselves once what they wait for is done or skipped.");
        }
    }

    private static void AppendFilesChangedSection(StringBuilder text, IReadOnlyList<PlanRunEvent> events)
    {
        PlanRunEvent? filesChanged = events.LastOrDefault(e => e.Kind == RunEventKind.FilesChanged);
        if (filesChanged is not null)
        {
            text.AppendLine();
            text.AppendLine("## Files changed (git status)");
            text.AppendLine("```");
            text.AppendLine(filesChanged.Detail);
            text.AppendLine("```");
        }
    }

    private static void AppendChecksChangedByFleet(StringBuilder text, PlanRecord plan, IReadOnlyList<PlanRunEvent> events)
    {
        PlanRunEvent[] healed = events.Where(e => e.Kind == RunEventKind.CheckHealed).ToArray();
        if (healed.Length > 0)
        {
            text.AppendLine();
            text.AppendLine("## Checks changed by Fleet");
            foreach (PlanRunEvent e in healed)
            {
                string title = plan.Steps.FirstOrDefault(step => step.Id == e.StepId)?.Title ?? string.Empty;
                text.AppendLine($"- Step {e.StepId} ({title}): `{e.CheckBefore}` became `{e.CheckAfter}`. {e.Detail.ReplaceLineEndings(" ")}");
            }
        }
    }

    private static void AppendEnvironmentRepairs(StringBuilder text, IReadOnlyList<PlanRunEvent> events)
    {
        PlanRunEvent[] repaired = events.Where(e => e.Kind == RunEventKind.EnvironmentRepaired).ToArray();
        if (repaired.Length > 0)
        {
            text.AppendLine();
            text.AppendLine("## Environment repairs");
            foreach (PlanRunEvent e in repaired)
            {
                text.AppendLine($"- Step {e.StepId}: {e.Detail.ReplaceLineEndings(" ")}");
            }
        }
    }
}
