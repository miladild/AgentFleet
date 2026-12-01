namespace AgentFleet;

/// <summary>What the caller asks of one model attempt: the step and plan, the attempt and its tier, what it starts from, and the machines it is given.</summary>
internal sealed record AttemptRequest(
    PlanRecord Plan,
    PlanStep Step,
    int Attempt,
    string? LastFailure,
    string Tier,
    bool ParallelGroup,
    string? WorkspaceOverride = null,
    string? ModelMachineOverride = null,
    RoundContext? Round = null,
    CallLimit? Limit = null);
