namespace AgentFleet;

// One round of a step attempt on its repair ladder: the attempt it belongs to, and the rung and round the ladder counts it at.
internal sealed record LadderRound(StepAttemptSite Site, int Rung, int Round)
{
    // The run-log scope of the round, from its attempt's model result.
    public StepEventScope Scope => StepEventScope.Of(Site.Plan, Site.Step, Site.Attempt, Site.Tier, Site.Model, Rung, Round);
}

// The input of the whole-project check after a passing step: the ladder round it runs in, and whether that round is the plan's final validation.
internal sealed record FinalCheckInput(LadderRound Round, bool IsFinalValidation);
