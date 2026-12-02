namespace AgentFleet;

// The identity of one attempt at a step by its ids: the plan's id, the step's id and the attempt's number.
internal sealed record StepAttemptKey(string PlanId, int StepId, int Attempt);
