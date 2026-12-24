namespace AgentFleet;

/// <summary>
/// Whether another automatic pass of a step could go differently. A second pass is worth its time when the last one still moved, or
/// when something is new: another machine, the hub, a changed project, or an outage that is over. Otherwise it repeats the last one.
/// </summary>
internal static class RetryOutlook
{
    // One idle round happens in a pass that was getting somewhere; two in a row at its end mean the model has nothing left to try.
    private const int IdleRoundsThatEndIt = 2;

    /// <summary>Whether another pass would only repeat the last one.</summary>
    internal static bool WouldRepeat(PlanRecord plan, PlanStep step, IReadOnlyList<StepPass> passes, PlanRunnerServices services)
    {
        StepPass last = passes[^1];
        bool sameFailures = passes.Count > 1 && last.EndSignature is { } signature && signature == passes[^2].EndSignature;
        if (!sameFailures && last.IdleRoundsAtEnd < IdleRoundsThatEndIt)
        {
            return false;
        }

        return !last.HadOutage && !last.AnotherStepFinished &&
               !HasUnusedMachine(step, passes, services) && !HasUnusedHub(plan, step, passes, services);
    }

    // A worker the step may move to and has not used yet. One that was not ready when last probed would not be chosen.
    private static bool HasUnusedMachine(PlanStep step, IReadOnlyList<StepPass> passes, PlanRunnerServices services) =>
        step.Machine is null && services.Fleet is { } fleet && services.Health is { } health &&
        MachineAssignment.WorkspaceOrder(fleet.Nodes, step.Tier).Any(candidate =>
            !passes.Any(pass => pass.Used(candidate.Node.Name)) &&
            (!health.TryGetCachedNode(candidate.Node.Name, out NodeHealthSnapshot? snapshot) || snapshot.Ready));

    // The hub may help now but did not: it was not ready, or the hub mode changed since.
    private static bool HasUnusedHub(PlanRecord plan, PlanStep step, IReadOnlyList<StepPass> passes, PlanRunnerServices services) =>
        services.AllowsHubRescue(plan, step) && services.HubName is { } hub && !passes.Any(pass => pass.Used(hub));
}
