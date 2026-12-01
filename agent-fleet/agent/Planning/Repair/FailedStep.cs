namespace AgentFleet;

/// <summary>The step a repair packet is about: its plan, the step, and the check output that failed.</summary>
internal sealed record FailedStep(PlanRecord Plan, PlanStep Step, string Failure);
