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
}
