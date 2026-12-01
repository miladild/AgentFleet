namespace AgentFleet;

/// <summary>
/// An attempt at a step whose model machine failed: which step, tier and attempt it was, the model that failed, and the
/// workspace it ran in. Recovery names these in the events it writes.
/// </summary>
internal sealed record FailedAttempt(PlanRecord Plan, PlanStep Step, string Tier, int Attempt, string? FailedModel, string? Workspace)
{
    /// <summary>The failed model's name for a message, or the phrase used when no model was recorded.</summary>
    public string FailedNodeName => FailedModel ?? "the selected model machine";
}
