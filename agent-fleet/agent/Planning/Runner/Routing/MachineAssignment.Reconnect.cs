using System.Runtime.ExceptionServices;

namespace AgentFleet;

internal sealed partial class MachineAssignment
{
    private static readonly TimeSpan[] ReconnectPauses =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(60),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(10),
        TimeSpan.FromMinutes(15)
    ];

    // The worker project's files go back to the hub after a check, whether it passed or failed (or was killed).
    internal async Task SyncCheckedWorkspaceAsync(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine,
        string? modelNode, IWorkerWorkspaceSession workspace, CancellationToken cancellationToken)
    {
        await SyncToHubWithReconnectAsync(plan, step, attempt, workspace, cancellationToken, cancellationToken);
        _store.AddEvent(plan.Id,
            RunEvents.ForStep(step.Id, attempt, tier, RunEventKind.WorkspaceSynced, "Synced the worker project after verification; the checked changes are now in the hub checkout.")
                with { Node = machine, ModelNode = modelNode, WorkspaceNode = machine });
    }

    internal Task SyncToHubWithReconnectAsync(IWorkerWorkspaceSession worker, CancellationToken cancellationToken) =>
        RunWithReconnectsAsync(worker, worker.SyncToHubAsync, "syncing changes to the hub", cancellationToken, cancellationToken);

    internal Task SyncToHubWithReconnectAsync(PlanRecord plan, PlanStep step, int attempt, IWorkerWorkspaceSession worker,
        CancellationToken operationToken, CancellationToken pauseToken) =>
        RunWithReconnectsAsync(worker, worker.SyncToHubAsync, "syncing changes to the hub", operationToken, pauseToken,
            new ReconnectLog(plan, step, attempt, step.Tier));

    internal Task RefreshFromHubWithReconnectAsync(PlanRecord plan, PlanStep step, int attempt, IWorkerWorkspaceSession worker,
        CancellationToken operationToken, CancellationToken pauseToken) =>
        RunWithReconnectsAsync(worker, worker.RefreshFromHubAsync, "refreshing from the hub", operationToken, pauseToken,
            new ReconnectLog(plan, step, attempt, step.Tier));

    private Task RunWithReconnectsAsync(
        IWorkerWorkspaceSession worker,
        Func<CancellationToken, Task> operation,
        string operationName,
        CancellationToken operationToken,
        CancellationToken pauseToken,
        ReconnectLog? log = null) =>
        RunWithReconnectsAsync<bool>(worker, async token =>
        {
            await operation(token);
            return true;
        }, operationName, operationToken, pauseToken, log);

    /// <summary>
    /// Runs a worker call. When the connection drops (as <paramref name="shouldReconnect"/> decides, by default a transport
    /// failure), it waits through the reconnect pauses in turn, reconnects, and runs the call again, and gives up with the last
    /// failure when the pauses are used up. Long pauses are written to the run log when <paramref name="log"/> is given.
    /// </summary>
    internal async Task<T> RunWithReconnectsAsync<T>(
        IWorkerWorkspaceSession worker,
        Func<CancellationToken, Task<T>> operation,
        string operationName,
        CancellationToken operationToken,
        CancellationToken pauseToken,
        ReconnectLog? log = null,
        Func<Exception, CancellationToken, Task<bool>>? shouldReconnect = null)
    {
        shouldReconnect ??= (exception, _) => Task.FromResult(IsWorkerTransportFailure(exception));
        Exception lastFailure;
        try
        {
            return await operation(operationToken);
        }
        catch (Exception exception)
        {
            if (!await shouldReconnect(exception, pauseToken)) throw;
            lastFailure = exception;
        }

        foreach (TimeSpan pause in ReconnectPauses)
        {
            RecordReconnectWait(worker, log, lastFailure, pause);
            _logger.LogWarning(lastFailure,
                "Worker {Machine} lost its connection while {Operation}; waiting {Delay} before reconnecting.",
                worker.Machine, operationName, Duration(pause));
            await DelayBeforeRetryAsync(pause, pauseToken);
            try
            {
                await worker.ReconnectAsync(operationToken);
                return await operation(operationToken);
            }
            catch (Exception exception)
            {
                if (!await shouldReconnect(exception, pauseToken)) throw;
                lastFailure = exception;
            }
        }

        ExceptionDispatchInfo.Capture(lastFailure).Throw();
        throw new InvalidOperationException("Unreachable after rethrowing the final worker transport failure.");
    }

    /// <summary>Writes a reconnect pause of a minute or more to the run log; shorter pauses are not worth a line.</summary>
    private void RecordReconnectWait(IWorkerWorkspaceSession worker, ReconnectLog? log, Exception failure, TimeSpan pause)
    {
        if (log is null || pause < TimeSpan.FromMinutes(1))
        {
            return;
        }

        _store.AddEvent(log.Plan.Id,
            RunEvents.ForStep(log.Step.Id, log.Attempt, log.Tier, RunEventKind.Waiting, $"Worker {worker.Machine} is unreachable ({RunText.Summarize(failure.Message)}); waiting {Duration(pause)} before reconnecting. The worker keeps this step's edits; nothing is lost.")
                with { Node = worker.Machine, ModelNode = worker.Machine, WorkspaceNode = worker.Machine });
    }
}
