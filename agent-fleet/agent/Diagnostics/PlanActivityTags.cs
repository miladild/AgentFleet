namespace AgentFleet;

/// <summary>The position of a plan step attempt, round or check, as the plan telemetry spans tag it.</summary>
internal sealed record PlanActivityTags(
    string PlanId,
    int StepId,
    int Attempt,
    int Round,
    int Rung,
    string? WorkspaceNode,
    string? ModelNode);
