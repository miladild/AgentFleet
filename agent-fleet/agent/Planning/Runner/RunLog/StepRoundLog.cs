namespace AgentFleet;

/// <summary>
/// Writes the run-log events of step rounds (a check, a send-back, an extra round) into the store.
/// </summary>
internal sealed class StepRoundLog(FleetPlanStore store)
{
    /// <summary>
    /// Appends a run-log event for a step round. The node is the model's machine, else the workspace's.
    /// </summary>
    internal void Record(StepEventScope at, string kind, string detail, IReadOnlyList<string>? changedFiles = null) =>
        store.AddEvent(at.PlanId, at.Event(kind, detail) with { ChangedFiles = changedFiles });
}
