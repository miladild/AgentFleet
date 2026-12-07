namespace AgentFleet;

/// <summary>
/// One attempt at a step as its rounds run it: the plan and step, the attempt and its tier, and the model attempt
/// that did the work.
/// </summary>
internal sealed record StepAttemptSite(PlanRecord Plan, PlanStep Step, int Attempt, string Tier, ModelAttemptResult Model)
{
    /// <summary>
    /// The run-log scope of a round of this attempt at the given rung and round, from the attempt's model node and the workspace's machine.
    /// </summary>
    public StepEventScope ScopeAt(int rung, int round) =>
        StepEventScope.For(new StepAttempt(Plan, Step, Attempt, Tier), Model.ModelNode, Model.Machine, rung, round);
}

/// <summary>
/// One round of a step attempt in its repair ladder: the attempt it belongs to, the rung and round the ladder
/// counts it at, and whether it is the plan's final validation.
/// </summary>
internal sealed record RepairRound(StepAttemptSite Site, int Rung, int Round, bool IsFinalValidation)
{
    /// <summary>The run-log scope of the round, from its attempt's model result.</summary>
    public StepEventScope Scope => Site.ScopeAt(Rung, Round);
}
