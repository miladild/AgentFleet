namespace AgentFleet;

// The plan facts a worker session needs: the test files frozen for the plan, and when the plan started, which tells a file
// created on the hub during the run from one the project already had. Null means the plan has none of them.
internal sealed record WorkerPlanScope(IReadOnlyList<PlanFrozenTestFile>? FrozenFiles, DateTimeOffset? PlanStartedUtc);
