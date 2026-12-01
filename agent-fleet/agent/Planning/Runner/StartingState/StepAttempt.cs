namespace AgentFleet;

/// <summary>One attempt at a plan step: the plan, the step, the attempt's number and the tier of model it runs on.</summary>
internal sealed record StepAttempt(PlanRecord Plan, PlanStep Step, int Number, string Tier);
