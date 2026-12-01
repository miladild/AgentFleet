namespace AgentFleet;

/// <summary>A requirement the task states, with the names of the tests that cover it once a tests step is accepted.</summary>
internal sealed record PlanRequirement(string Id, string Text, IReadOnlyList<string> CoveredBy);
