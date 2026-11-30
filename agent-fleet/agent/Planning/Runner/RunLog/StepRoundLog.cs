namespace AgentFleet;

// Writes the run-log events of step rounds (a check, a send-back, an extra round) into the store.
internal sealed class StepRoundLog(FleetPlanStore store)
{
    // Appends a run-log event for a step round. The node is the model's machine, else the workspace's.
    internal void Record(StepEventScope at, string kind, string detail, IReadOnlyList<string>? changedFiles = null) =>
        store.AddEvent(at.PlanId, at.Event(kind, detail) with { ChangedFiles = changedFiles });
}
