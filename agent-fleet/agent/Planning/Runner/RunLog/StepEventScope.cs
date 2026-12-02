namespace AgentFleet;

/// <summary>
/// The run-log scope of one step round: the plan, step, attempt and tier, the machines the model and the workspace ran on, and the rung and round.
/// </summary>
internal readonly record struct StepEventScope(string PlanId, int StepId, int Attempt, string Tier, string? ModelNode, string? WorkspaceNode,
    int Rung, int Round)
{
    /// <summary>
    /// The node most round events name: the model's machine, else the workspace's.
    /// </summary>
    public string? Node => ModelNode ?? WorkspaceNode;

    /// <summary>
    /// The run-log event of this round with the given kind and detail, carrying the scope's nodes. The store stamps its time.
    /// </summary>
    public PlanRunEvent Event(string kind, string detail) =>
        new(default, StepId, Attempt, kind, Tier, Node, detail, ModelNode, WorkspaceNode, Rung: Rung, Round: Round);

    /// <summary>
    /// The run-log scope of a step round, from the attempt's model result: its model node and the workspace's machine.
    /// </summary>
    public static StepEventScope Of(StepAttemptSite site, int rung, int round) =>
        For(new StepAttempt(site.Plan, site.Step, site.Attempt, site.Tier), site.Model.ModelNode, site.Model.Machine, rung, round);

    /// <summary>
    /// The run-log scope of a step round from its two nodes: the model's machine and the workspace's machine, either of which may be null.
    /// </summary>
    public static StepEventScope For(StepAttempt attempt, string? modelNode, string? workspaceNode, int rung, int round) =>
        new(attempt.Plan.Id, attempt.Step.Id, attempt.Number, attempt.Tier, modelNode, workspaceNode, rung, round);
}
