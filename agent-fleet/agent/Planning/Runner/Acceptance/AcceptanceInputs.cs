namespace AgentFleet;

/// <summary>One round of a step attempt on its repair ladder: the attempt it belongs to, and the rung and round the ladder counts it at.</summary>
internal sealed record LadderRound(StepAttemptSite Site, int Rung, int Round)
{
    /// <summary>The run-log scope of the round, from its attempt's model result.</summary>
    public StepEventScope Scope => StepEventScope.Of(Site, Rung, Round);
}

/// <summary>The input of the whole-project check after a passing step: the ladder round it runs in, and whether that round is the plan's final validation.</summary>
/// <param name="Round">The ladder round the check runs in.</param>
/// <param name="IsFinalValidation">True when that round is the plan's final validation.</param>
internal sealed record FinalCheckInput(LadderRound Round, bool IsFinalValidation);
