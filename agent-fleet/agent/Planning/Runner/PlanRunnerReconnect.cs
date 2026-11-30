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

    internal Task RefreshFromHubWithReconnectAsync(IWorkerWorkspaceSession worker, CancellationToken cancellationToken) =>
        _machines.RefreshFromHubWithReconnectAsync(worker, cancellationToken);

    internal Task RefreshFromHubWithReconnectAsync(PlanRecord plan, PlanStep step, int attempt, IWorkerWorkspaceSession worker,
        CancellationToken operationToken, CancellationToken pauseToken) =>
        _machines.RefreshFromHubWithReconnectAsync(plan, step, attempt, worker, operationToken, pauseToken);

    private Task<T> RunWithReconnectsAsync<T>(
        IWorkerWorkspaceSession worker,
        Func<CancellationToken, Task<T>> operation,
        string operationName,
        CancellationToken operationToken,
        CancellationToken pauseToken,
        PlanRecord? plan = null,
        PlanStep? step = null,
        int? attempt = null,
        string? tier = null,
        Func<Exception, CancellationToken, Task<bool>>? shouldReconnect = null) =>
        _machines.RunWithReconnectsAsync(worker, operation, operationName, operationToken, pauseToken, plan, step, attempt, tier,
            shouldReconnect);

    private static Task<bool> IsWorkerCheckTransportFailureAsync(
        Exception exception, IWorkerWorkspaceSession workspace, CancellationToken cancellationToken) =>
        MachineAssignment.IsWorkerCheckTransportFailureAsync(exception, workspace, cancellationToken);

    /// <summary>
    /// A failure of the network or a machine rather than of the model's work: nothing answered, the connection
    /// broke, or Ollama said it was overloaded or down. Worth waiting for; a bad answer is not.
    /// </summary>
    internal static bool IsTransient(Exception exception) => MachineAssignment.IsTransient(exception);

    private static TimeSpan DefaultTransientDelay(int wait) => MachineAssignment.DefaultTransientDelay(wait);

    private static string Duration(TimeSpan delay) => MachineAssignment.Duration(delay);
}
