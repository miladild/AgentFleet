namespace AgentFleet;

/// <summary>
/// A step that needs another machine after a failure: the plan, the step and its tier, and whether the model (true) or the
/// workspace (false) is being moved.
/// </summary>
internal sealed record RetryRequest(PlanRecord Plan, PlanStep Step, string Tier, bool ModelRoute);
