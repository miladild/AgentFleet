using System.Text;

namespace AgentFleet;

/// <summary>
/// The run report's step list: each step with the models, workspaces, healing, wait and repair ladder its events show.
/// </summary>
internal static partial class PlanDocuments
{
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
        AppendStepModels(text, events, step.Id);
        AppendStepWorkspaces(text, events, step.Id);

        PlanRunEvent[] stepEvents = events.Where(e => e.StepId == step.Id).ToArray();
        AppendStepHealing(text, stepEvents);
        AppendStepWaiting(text, plan, step);
        AppendStepRepairLadder(text, stepEvents);
    }

    private static void AppendStepModels(StringBuilder text, IReadOnlyList<PlanRunEvent> events, int stepId)
    {
        string[] modelNodes = DistinctNodes(
            events.Where(e => e.StepId == stepId && (e.Kind is RunEventKind.AttemptStarted or RunEventKind.AttemptEnded or RunEventKind.ModelFailed)),
            e => e.ModelNode ?? e.Node);
        if (modelNodes.Length > 0)
        {
            text.AppendLine($"  - Model: {string.Join(", ", modelNodes)}");
        }
    }

    private static void AppendStepWorkspaces(StringBuilder text, IReadOnlyList<PlanRunEvent> events, int stepId)
    {
        string[] workspaces = DistinctNodes(
            events.Where(e => e.StepId == stepId && (e.Kind is RunEventKind.WorkspaceStaged or RunEventKind.WorkspaceSynced)),
            e => e.WorkspaceNode ?? e.Node);
        if (workspaces.Length > 0)
        {
            text.AppendLine($"  - Workspace and checks: {string.Join(", ", workspaces)}");
        }
    }

    // The node names of the given events, without blanks or repeats, in the order they first appear.
    private static string[] DistinctNodes(IEnumerable<PlanRunEvent> events, Func<PlanRunEvent, string?> nodeOf) =>
        events.Select(nodeOf)
            .Where(node => !string.IsNullOrWhiteSpace(node))
            .Select(node => node!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static void AppendStepHealing(StringBuilder text, PlanRunEvent[] stepEvents)
    {
        int healedChecks = stepEvents.Count(e => e.Kind == RunEventKind.CheckHealed);
        int repairs = stepEvents.Count(e => e.Kind == RunEventKind.EnvironmentRepaired && e.FailureClass == "Repaired");
        if (healedChecks > 0 || repairs > 0)
        {
            text.AppendLine($"  - Healing: {(healedChecks > 0 ? $"check changed {healedChecks} time{(healedChecks == 1 ? string.Empty : "s")}" : string.Empty)}" +
                            $"{(healedChecks > 0 && repairs > 0 ? ", " : string.Empty)}" +
                            $"{(repairs > 0 ? $"environment repaired {repairs} time{(repairs == 1 ? string.Empty : "s")}" : string.Empty)}");
        }
    }

    private static void AppendStepWaiting(StringBuilder text, PlanRecord plan, PlanStep step)
    {
        if (step.Status == StepStatus.Pending && PlanGraph.Unmet(plan, step).Where(dependency => dependency.IsStopped).ToArray() is { Length: > 0 } holdingBack)
        {
            text.AppendLine($"  - Waiting on {string.Join(", ", holdingBack.Select(dependency => $"#{dependency.Id}"))} (parked or stopped); not run.");
        }
    }

    private static void AppendStepRepairLadder(StringBuilder text, PlanRunEvent[] stepEvents)
    {
        int failedRounds = stepEvents.Count(RepairLadder.IsVerdictRound);
        int highestRung = stepEvents.Where(e => e.Rung is not null).Select(e => e.Rung!.Value).DefaultIfEmpty(RepairLadder.RequestedTierRung).Max();
        if (failedRounds > 0 || highestRung > RepairLadder.RequestedTierRung)
        {
            int undone = stepEvents.Count(e => e.Kind == RunEventKind.RoundRolledBack && e.FailureClass == "RolledBack");
            text.AppendLine($"  - Repair ladder: {failedRounds} failed round{(failedRounds == 1 ? string.Empty : "s")}, reached rung {highestRung} ({RepairLadder.Name(highestRung)})" +
                            (undone > 0 ? $"; {undone} round{(undone == 1 ? " was" : "s were")} undone because the check got worse" : string.Empty));
        }
    }
}
