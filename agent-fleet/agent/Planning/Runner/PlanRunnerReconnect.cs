namespace AgentFleet;

// Copying work between the hub and a worker, trying again when the connection drops. The logic lives in MachineAssignment;
// these forwarders keep the call sites in the other partial files unchanged.
internal sealed partial class PlanRunner
{
    private static bool IsWorkerTransportFailure(Exception? exception) =>
        MachineAssignment.IsWorkerTransportFailure(exception);

    // The worker project's files go back to the hub after a check, whether it passed or failed (or was killed).
    private Task SyncCheckedWorkspaceAsync(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model,
        IWorkerWorkspaceSession workspace, CancellationToken cancellationToken) =>
        _machines.SyncCheckedWorkspaceAsync(plan, step, attempt, tier, model.Machine, model.ModelNode, workspace, cancellationToken);

    internal Task SyncToHubWithReconnectAsync(IWorkerWorkspaceSession worker, CancellationToken cancellationToken) =>
        _machines.SyncToHubWithReconnectAsync(worker, cancellationToken);

    internal Task SyncToHubWithReconnectAsync(PlanRecord plan, PlanStep step, int attempt, IWorkerWorkspaceSession worker,
        CancellationToken operationToken, CancellationToken pauseToken) =>
        _machines.SyncToHubWithReconnectAsync(plan, step, attempt, worker, operationToken, pauseToken);

    internal Task RefreshFromHubWithReconnectAsync(PlanRecord plan, PlanStep step, int attempt, IWorkerWorkspaceSession worker,
        CancellationToken operationToken, CancellationToken pauseToken) =>
        _machines.RefreshFromHubWithReconnectAsync(plan, step, attempt, worker, operationToken, pauseToken);

    /// <summary>
    /// A failure of the network or a machine rather than of the model's work: nothing answered, the connection
    /// broke, or Ollama said it was overloaded or down. Worth waiting for; a bad answer is not.
    /// </summary>
    internal static bool IsTransient(Exception exception) => MachineAssignment.IsTransient(exception);

    private static string Duration(TimeSpan delay) => MachineAssignment.Duration(delay);
}
