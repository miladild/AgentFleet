namespace AgentFleet;

/// <summary>Where a worker's long reconnect pauses are written in the run log: the step, attempt and tier the worker call belongs to.</summary>
internal sealed record ReconnectLog(PlanRecord Plan, PlanStep Step, int? Attempt, string? Tier);
