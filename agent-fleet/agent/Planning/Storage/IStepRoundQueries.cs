namespace AgentFleet;

/// <summary>
/// Counts and checks over a step's run-log events since its last retry by hand, read from the plan as it is stored now.
/// </summary>
internal interface IStepRoundQueries : IPlanRunLog
{
    /// <summary>How many of a step's rounds since its last retry by hand were classified as this failure class.</summary>
    int CountClassifiedRounds(string planId, int stepId, FailureClass failureClass);

    /// <summary>How many times a step waited since its last retry by hand.</summary>
    int CountWaitingEvents(string planId, int stepId);

    /// <summary>Whether the one extra round of this kind already ran for the step in this attempt since its last fresh start.</summary>
    bool RoundWritten(string planId, int stepId, int attempt, string kind);
}
