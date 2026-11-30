namespace AgentFleet;

// The run-log scope of one step round: the plan, step, attempt and tier, the machines the model and the workspace ran on, and the rung and round.
internal readonly record struct StepEventScope(string PlanId, int StepId, int Attempt, string Tier, string? ModelNode, string? WorkspaceNode,
    int Rung, int Round)
{
    // The node most round events name: the model's machine, else the workspace's.
    public string? Node => ModelNode ?? WorkspaceNode;

    // The run-log event of this round with the given kind and detail, carrying the scope's nodes. The store stamps its time.
    public PlanRunEvent Event(string kind, string detail) =>
        new(default, StepId, Attempt, kind, Tier, Node, detail, ModelNode, WorkspaceNode, Rung: Rung, Round: Round);

    // The run-log scope of a step round, from the attempt's model result: its model node and the workspace's machine.
    public static StepEventScope Of(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model, int rung, int round) =>
        For(plan, step, attempt, tier, model.ModelNode, model.Machine, rung, round);

    // The run-log scope of a step round from its two nodes: the model's machine and the workspace's machine, either of which may be null.
    public static StepEventScope For(PlanRecord plan, PlanStep step, int attempt, string tier, string? modelNode, string? workspaceNode,
        int rung, int round) =>
        new(plan.Id, step.Id, attempt, tier, modelNode, workspaceNode, rung, round);
}
