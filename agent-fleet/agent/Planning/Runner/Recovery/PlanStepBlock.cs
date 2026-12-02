namespace AgentFleet;

// A step that stops its plan after a restart: the plan's id and the plan it was read from, the step that is blocked and the reason.
internal sealed record PlanStepBlock(string PlanId, PlanRecord Plan, PlanStep Step, string Reason);
