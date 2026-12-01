namespace AgentFleet;

// One attempt at a step as its rounds run it: the plan and step, the attempt and its tier, and the model attempt that did the work.
internal sealed record StepAttemptSite(PlanRecord Plan, PlanStep Step, int Attempt, string Tier, ModelAttemptResult Model);

// One round of a step attempt in its repair ladder: the attempt it belongs to, the rung and round the ladder counts it at, and
// whether it is the plan's final validation.
internal sealed record RepairRound(StepAttemptSite Site, int Rung, int Round, bool IsFinalValidation)
{
    // The run-log scope of the round, from its attempt's model result.
    public StepEventScope Scope => StepEventScope.Of(Site.Plan, Site.Step, Site.Attempt, Site.Tier, Site.Model, Rung, Round);
}
