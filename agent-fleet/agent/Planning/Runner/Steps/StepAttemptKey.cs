namespace AgentFleet;

/// <summary>
/// The identity of one attempt at a step: the plan's id, the step's id and the attempt's number.
/// </summary>
internal sealed record StepAttemptKey(string PlanId, int StepId, int Attempt);
