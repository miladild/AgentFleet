namespace AgentFleet;

/// <summary>A step that stops its plan after a restart: the plan's id, the plan it was read from, the blocked step and the reason.</summary>
internal sealed record PlanStepBlock(string PlanId, PlanRecord Plan, PlanStep Step, string Reason);
