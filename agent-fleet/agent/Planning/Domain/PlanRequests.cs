namespace AgentFleet;

/// <summary>A request that sets the machine a plan step runs on, by step number.</summary>
internal sealed record StepMachineRequest(int StepId, string? Machine);

/// <summary>
/// The settings a user sends when approving a plan: whether to export it to the project, its recovery scope, how
/// broken checks are healed, the automatic retry count and the review mode.
/// </summary>
internal sealed record PlanApprovalRequest(
    bool ExportToProject = false,
    string? RecoveryScope = null,
    string? HealChecks = null,
    int? AutoRetries = null,
    string? Review = null);
