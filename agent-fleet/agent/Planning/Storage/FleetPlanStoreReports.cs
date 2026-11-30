using System.Text;

namespace AgentFleet;

// Plan reports: the Markdown of a plan, and the morning-after run report with its step timings and timeline.
internal sealed partial class FleetPlanStore
{
    public static string ToMarkdown(PlanRecord plan)
    {
        var text = new StringBuilder();
        AppendMarkdownHeader(text, plan);
        AppendMarkdownGoal(text, plan);
        AppendMarkdownDiagram(text, plan);
        AppendMarkdownSteps(text, plan);

        return text.ToString().TrimEnd() + "\n";
    }

    private static void AppendMarkdownHeader(StringBuilder text, PlanRecord plan)
    {
        text.AppendLine($"# {plan.Title}");
        text.AppendLine();
        text.AppendLine($"Status: {plan.Status.Replace('-', ' ')}. {Marker(plan.Id)}");
        if (plan.WorkingDirectory is not null)
        {
            text.AppendLine($"Working directory: `{plan.WorkingDirectory}`");
        }

        text.AppendLine($"Recovery scope: {(PlanRecoveryScope.AllowsHubRescue(plan.RecoveryScope) ? "hub model rescue allowed after worker failure" : "worker only")}");
        text.AppendLine($"A parked step is retried automatically: {(PlanAutoRetry.For(plan) is var retries and > 0 ? $"up to {retries} time{(retries == 1 ? string.Empty : "s")}" : "never")}");
        text.AppendLine($"Second opinion: {(PlanSecondOpinion.IsOn(plan) ? "a model that did not write the code reads each step before it is accepted" : "off")}");
        if (plan.RunDeadlineUtc is { } deadline)
        {
            text.AppendLine($"Run deadline: {Local(deadline)}.");
        }

        if (plan.ExportedPlanPath is not null)
        {
            text.AppendLine($"Exported copy: `{plan.ExportedPlanPath}`");
        }
    }

    private static void AppendMarkdownGoal(StringBuilder text, PlanRecord plan)
    {
        text.AppendLine();
        text.AppendLine("## Goal");
        text.AppendLine(string.IsNullOrWhiteSpace(plan.Goal) ? "(none given)" : plan.Goal);

        AppendList(text, "Assumptions", plan.Assumptions);
        AppendList(text, "Open questions", plan.OpenQuestions);
        AppendList(text, "Risks", plan.Risks);
        AppendRequirements(text, plan.Requirements);
    }

    private static void AppendMarkdownDiagram(StringBuilder text, PlanRecord plan)
    {
        if (plan.Diagram is not null)
        {
            text.AppendLine();
            text.AppendLine("## Diagram");
            text.AppendLine("```mermaid");
            text.AppendLine(plan.Diagram);
            text.AppendLine("```");
        }

        if (plan.DiagramNote is not null)
        {
            text.AppendLine();
            text.AppendLine($"_{plan.DiagramNote}_");
        }
    }

    private static void AppendMarkdownSteps(StringBuilder text, PlanRecord plan)
    {
        text.AppendLine();
        text.AppendLine("## Steps");
        foreach (PlanStep step in plan.Steps)
        {
            AppendMarkdownStep(text, plan, step);
        }
    }

    private static void AppendMarkdownStep(StringBuilder text, PlanRecord plan, PlanStep step)
    {
        string box = step.Status switch
        {
            StepStatus.Done => "[x]",
            StepStatus.Failed or StepStatus.Parked => "[!]",
            StepStatus.Running => "[~]",
            _ => "[ ]"
        };
        string machine = step.Machine is null ? string.Empty : $", machine: {step.Machine}";
        text.AppendLine($"- {box} **{step.Id}. {step.Title}** ({step.Tier}{machine})");
        if (step.Kind is not null) text.AppendLine($"  - Kind: {step.Kind}");
        if (!string.IsNullOrWhiteSpace(step.Detail))
        {
            text.AppendLine($"  - {step.Detail.ReplaceLineEndings(" ")}");
        }

        if (step.Files.Count > 0)
        {
            text.AppendLine($"  - Files: {string.Join(", ", step.Files.Select(file => $"`{file}`"))}");
        }

        if (step.ParallelGroup is not null)
        {
            text.AppendLine($"  - Parallel group: `{step.ParallelGroup}` (runs alongside consecutive steps with the same label when safe)");
        }

        AppendMarkdownDependencies(text, plan, step);
        AppendMarkdownStepChoices(text, plan, step);
    }

    private static void AppendMarkdownDependencies(StringBuilder text, PlanRecord plan, PlanStep step)
    {
        // Only what differs from the chain is worth a line.
        List<PlanStep> unspecified = plan.Steps.Select(candidate => candidate with { DependsOn = null }).ToList();
        if (step.DependsOn is { Count: > 0 } declared && !declared.SequenceEqual(PlanGraph.DependenciesOf(unspecified, step with { DependsOn = null })))
        {
            text.AppendLine($"  - Depends on: {string.Join(", ", declared.Select(id => $"step {id}"))}");
        }
    }

    private static void AppendMarkdownStepChoices(StringBuilder text, PlanRecord plan, PlanStep step)
    {
        // A step's own choices, when it has any, as the plan file would write them.
        if (step.AutoRetries is { } stepRetries)
        {
            text.AppendLine($"  - Retries: {stepRetries}");
        }

        if (step.Rescue is not null)
        {
            text.AppendLine($"  - Rescue: {step.Rescue}");
        }

        if (step.Review is not null)
        {
            text.AppendLine($"  - Review: {step.Review}");
        }

        if (step.Verify is not null)
        {
            text.AppendLine($"  - {(step.Id == plan.Steps[^1].Id ? "Runner final validation" : "Verify")}: `{step.Verify}`");
        }

        if (step.OriginalVerify is not null)
        {
            text.AppendLine($"  - Check changed by the fleet: it was `{step.OriginalVerify}`");
        }

        text.AppendLine($"  - Backend restart: {(step.RetrySafe ? "this local step may resume automatically" : "pause for review before retrying")}");

        if (!string.IsNullOrWhiteSpace(step.Note))
        {
            text.AppendLine($"  - Note: {step.Note.ReplaceLineEndings(" ")}");
        }
    }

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

        PlanStep[] stopped = plan.Steps.Where(step => StepStatus.IsStopped(step.Status)).ToArray();
        PlanStep[] waiting = plan.Steps.Where(step => step.Status == StepStatus.Pending && PlanGraph.Unmet(plan, step).Any(dependency => StepStatus.IsStopped(dependency.Status))).ToArray();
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
        text.AppendLine($"Status: **{plan.Status.Replace('-', ' ')}**. {Marker(plan.Id)}");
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
        int done = plan.Steps.Count(step => step.Status == StepStatus.Done);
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
        text.AppendLine($"## Where it stopped");
        foreach (PlanStep stoppedStep in stopped)
        {
            PlanRunEvent? parkedEvent = events.LastOrDefault(e => e.StepId == stoppedStep.Id && e.Kind == RunEventKind.StepParked);
            text.AppendLine($"Step {stoppedStep.Id}, {stoppedStep.Title}: {stoppedStep.Note}" +
                            (parkedEvent?.FailureSignature is { Length: > 0 } cause ? $" (cause: {cause})" : string.Empty));
        }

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

    private static void AppendReportSteps(StringBuilder text, PlanRecord plan, IReadOnlyList<PlanRunEvent> events)
    {
        text.AppendLine();
        text.AppendLine("## Steps");
        foreach (PlanStep step in plan.Steps)
        {
            string box = step.Status switch { StepStatus.Done => "[x]", StepStatus.Failed => "[!]", StepStatus.Parked => "[p]", StepStatus.Running => "[~]", _ => "[ ]" };
            string took = step.StartedUtc is not null && step.CompletedUtc is not null
                ? $", {Duration(step.CompletedUtc.Value - step.StartedUtc.Value)}"
                : string.Empty;
            text.AppendLine($"- {box} {step.Id}. {step.Title} ({step.Tier}, {step.Attempts} attempt(s){took})");
            if (!string.IsNullOrWhiteSpace(step.Note))
            {
                text.AppendLine($"  - {step.Note.ReplaceLineEndings(" ")}");
            }

            AppendStepDetails(text, plan, events, step);
        }
    }

    // The models, workspaces, healing, wait and repair ladder that one step's events show.
    private static void AppendStepDetails(StringBuilder text, PlanRecord plan, IReadOnlyList<PlanRunEvent> events, PlanStep step)
    {
        string[] modelNodes = events.Where(e => e.StepId == step.Id &&
                (e.Kind is RunEventKind.AttemptStarted or RunEventKind.AttemptEnded or RunEventKind.ModelFailed) &&
                !string.IsNullOrWhiteSpace(e.ModelNode ?? e.Node))
            .Select(e => e.ModelNode ?? e.Node!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (modelNodes.Length > 0)
        {
            text.AppendLine($"  - Model: {string.Join(", ", modelNodes)}");
        }

        string[] workspaces = events.Where(e => e.StepId == step.Id &&
                (e.Kind is RunEventKind.WorkspaceStaged or RunEventKind.WorkspaceSynced) &&
                !string.IsNullOrWhiteSpace(e.WorkspaceNode ?? e.Node))
            .Select(e => e.WorkspaceNode ?? e.Node!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (workspaces.Length > 0)
        {
            text.AppendLine($"  - Workspace and checks: {string.Join(", ", workspaces)}");
        }

        PlanRunEvent[] stepEvents = events.Where(e => e.StepId == step.Id).ToArray();
        int healedChecks = stepEvents.Count(e => e.Kind == RunEventKind.CheckHealed);
        int repairs = stepEvents.Count(e => e.Kind == RunEventKind.EnvironmentRepaired && e.FailureClass == "Repaired");
        if (healedChecks > 0 || repairs > 0)
        {
            text.AppendLine($"  - Healing: {(healedChecks > 0 ? $"check changed {healedChecks} time{(healedChecks == 1 ? string.Empty : "s")}" : string.Empty)}" +
                            $"{(healedChecks > 0 && repairs > 0 ? ", " : string.Empty)}" +
                            $"{(repairs > 0 ? $"environment repaired {repairs} time{(repairs == 1 ? string.Empty : "s")}" : string.Empty)}");
        }

        if (step.Status == StepStatus.Pending && PlanGraph.Unmet(plan, step).Where(dependency => StepStatus.IsStopped(dependency.Status)).ToArray() is { Length: > 0 } holdingBack)
        {
            text.AppendLine($"  - Waiting on {string.Join(", ", holdingBack.Select(dependency => $"#{dependency.Id}"))} ({"parked or stopped"}); not run.");
        }

        int failedRounds = stepEvents.Count(RepairLadder.IsVerdictRound);
        int highestRung = stepEvents.Where(e => e.Rung is not null).Select(e => e.Rung!.Value).DefaultIfEmpty(RepairLadder.RequestedTierRung).Max();
        if (failedRounds > 0 || highestRung > RepairLadder.RequestedTierRung)
        {
            int undone = stepEvents.Count(e => e.Kind == RunEventKind.RoundRolledBack && e.FailureClass == "RolledBack");
            text.AppendLine($"  - Repair ladder: {failedRounds} failed round{(failedRounds == 1 ? string.Empty : "s")}, reached rung {highestRung} ({RepairLadder.Name(highestRung)})" +
                            (undone > 0 ? $"; {undone} round{(undone == 1 ? " was" : "s were")} undone because the check got worse" : string.Empty));
        }
    }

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

    private static string Local(DateTimeOffset moment) => moment.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private static string Duration(TimeSpan span) =>
        span.TotalHours >= 1 ? $"{(int)span.TotalHours} h {span.Minutes} min"
        : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes} min {span.Seconds} s"
        : $"{Math.Max(0, (int)span.TotalSeconds)} s";

    private static void AppendList(StringBuilder text, string heading, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        text.AppendLine();
        text.AppendLine($"## {heading}");
        foreach (string item in items)
        {
            text.AppendLine($"- {item}");
        }
    }

    private static void AppendRequirements(StringBuilder text, IReadOnlyList<PlanRequirement>? requirements)
    {
        if (requirements is not { Count: > 0 })
        {
            return;
        }

        text.AppendLine();
        text.AppendLine("## Requirements");
        foreach (PlanRequirement requirement in requirements)
        {
            text.AppendLine($"- {requirement.Id}: {requirement.Text}");
            text.AppendLine($"  Covered by: {(requirement.CoveredBy.Count == 0 ? "no test yet" : string.Join(", ", requirement.CoveredBy))}");
        }
    }
}
