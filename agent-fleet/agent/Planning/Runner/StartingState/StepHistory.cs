namespace AgentFleet;

/// <summary>
/// The step-start bookkeeping the step's checks and its recovery both read: the work baselines taken when a step starts, and the
/// starting state the step is checked against.
/// </summary>
internal sealed record StepHistory(StepBaselines Baselines, StepStartingState StartingState);
