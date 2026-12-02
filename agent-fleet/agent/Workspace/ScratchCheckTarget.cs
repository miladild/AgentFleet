namespace AgentFleet;

/// <summary>
/// The plan, step and machine a scratch check verifies. It is passed as plain values to every workspace manager.
/// </summary>
internal sealed record ScratchCheckTarget(string PlanId, string? WorkingDirectory, int StepId, string Machine);
