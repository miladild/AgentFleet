namespace AgentFleet;

// The plan, step and machine a scratch check verifies: passed as plain values to every workspace manager.
internal sealed record ScratchCheckTarget(string PlanId, string? WorkingDirectory, int StepId, string Machine);
