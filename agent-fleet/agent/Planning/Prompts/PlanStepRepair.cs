namespace AgentFleet;

/// <summary>What an earlier attempt left for this one: the brief of earlier rounds, the retry route, and whether the failure is in the brief.</summary>
internal sealed record PlanStepRepair(string? Brief = null, string? RetryRoute = null, bool FailureInBrief = false);
