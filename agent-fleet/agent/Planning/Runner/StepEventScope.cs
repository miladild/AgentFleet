namespace AgentFleet;

// The run-log scope of one step round: the plan, step, attempt and tier, the machines the model and the workspace ran on, and the rung and round.
internal readonly record struct StepEventScope(string PlanId, int StepId, int Attempt, string Tier, string? ModelNode, string? WorkspaceNode,
    int Rung, int Round)
{
    // The node most round events name: the model's machine, else the workspace's.
    public string? Node => ModelNode ?? WorkspaceNode;
}
