namespace AgentFleet;

/// <summary>
/// The plan facts a worker session needs: the test files frozen for the plan, and when the plan started. The start time tells a file created on the hub during the run from one the project already had. Null means the plan has none of them.
/// </summary>
internal sealed record WorkerPlanScope(IReadOnlyList<PlanFrozenTestFile>? FrozenFiles, DateTimeOffset? PlanStartedUtc);
