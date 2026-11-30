namespace AgentFleet;

// Which machine runs a step: choosing, rerouting after a failure and waiting for one to come back. The logic lives in
// MachineAssignment; these forwarders keep the call sites in the other partial files unchanged.
internal sealed partial class PlanRunner
{
    private TimeSpan DelayWithinRunDeadline(PlanRecord plan, TimeSpan requested) =>
        _machines.DelayWithinRunDeadline(plan, requested);

    private Task DelayBeforeRetryAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        _machines.DelayBeforeRetryAsync(delay, cancellationToken);

    private Task<(string? ModelOverride, int Waits)> WaitForInfrastructureRecoveryAsync(
        PlanRecord plan,
        PlanStep step,
        string tier,
        string? failedModel,
        string? workspace,
        int attempt,
        string? failure,
        int waits,
        CancellationToken cancellationToken,
        bool allowRoute = true) =>
        _machines.WaitForInfrastructureRecoveryAsync(plan, step, tier, failedModel, workspace, attempt, failure, waits,
            cancellationToken, allowRoute);

    private Task<string?> RouteFailedModelAsync(
        PlanRecord plan,
        PlanStep step,
        string tier,
        string? failedModel,
        string? workspace,
        int attempt,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? recentlyFailed = null) =>
        _machines.RouteFailedModelAsync(plan, step, tier, failedModel, workspace, attempt, cancellationToken, recentlyFailed);

    internal static string? ModelMachineFor(
        FleetMode? mode,
        string? explicitlyPinnedMachine,
        string? workspaceMachine,
        string? aggressiveHubMachine) =>
        MachineAssignment.ModelMachineFor(mode, explicitlyPinnedMachine, workspaceMachine, aggressiveHubMachine);

    private Task<(string? Machine, string Detail)> SelectRetryMachineAsync(
        PlanRecord plan,
        PlanStep step,
        string tier,
        CancellationToken cancellationToken,
        bool modelRoute = false) =>
        _machines.SelectRetryMachineAsync(plan, step, tier, cancellationToken, modelRoute);

    private Task<string> SelectWorkspaceMachineAsync(PlanRecord plan, PlanStep step, string tier, CancellationToken cancellationToken) =>
        _machines.SelectWorkspaceMachineAsync(plan, step, tier, cancellationToken);

    private static bool IsWorkerSelectionTemporarilyUnavailable(string message) =>
        MachineAssignment.IsWorkerSelectionTemporarilyUnavailable(message);
}
