namespace AgentFleet;

/// <summary>A model call is stopped sooner than the usual attempt timeout when the step or the plan is about to run out of time.</summary>
/// <param name="Duration">The longest the call may run before it is stopped.</param>
/// <param name="Reason">Said in the run log: why the call was stopped when it was ("the step's working time ran out").</param>
internal sealed record CallLimit(TimeSpan Duration, string Reason);
