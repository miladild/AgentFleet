namespace AgentFleet;

internal sealed record StepMachineRequest(int StepId, string? Machine);

internal sealed record PlanApprovalRequest(
    bool ExportToProject = false,
    string? RecoveryScope = null,
    string? HealChecks = null,
    int? AutoRetries = null,
    string? Review = null);
