using System.Runtime.ExceptionServices;

namespace AgentFleet;

/// <summary>Copies a step's work between the hub and a worker, and reconnects and retries when the worker's connection drops.</summary>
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

    /// <summary>
    /// Copies the worker project's files back to the hub after a check, whether the check passed, failed or was killed, so the
    /// checked changes are in the hub checkout. Records the sync in the run log.
    /// </summary>
    internal async Task SyncCheckedWorkspaceAsync(StepAttemptSite site, IWorkerWorkspaceSession workspace, CancellationToken cancellationToken)
    {
        await SyncToHubWithReconnectAsync(new StepAttempt(site.Plan, site.Step, site.Attempt, site.Step.Tier), workspace, cancellationToken, cancellationToken);
        _store.AddEvent(site.Plan.Id,
            RunEvents.ForStep(site.Step.Id, site.Attempt, site.Tier, RunEventKind.WorkspaceSynced, "Synced the worker project after verification; the checked changes are now in the hub checkout.")
                with { Node = site.Model.Machine, ModelNode = site.Model.ModelNode, WorkspaceNode = site.Model.Machine });
    }

    /// <summary>Syncs the worker's files to the hub, reconnecting and retrying when the connection drops.</summary>
    internal Task SyncToHubWithReconnectAsync(IWorkerWorkspaceSession worker, CancellationToken cancellationToken) =>
        RunWithReconnectsAsync(worker, worker.SyncToHubAsync, new ReconnectCall("syncing changes to the hub", cancellationToken, cancellationToken));

    /// <summary>
    /// Syncs the worker's files to the hub for a step attempt. The operation token cancels the copy and the pause token cancels
    /// the reconnect waits. Long pauses are written to the attempt's run log.
    /// </summary>
    internal Task SyncToHubWithReconnectAsync(StepAttempt attempt, IWorkerWorkspaceSession worker,
        CancellationToken operationToken, CancellationToken pauseToken) =>
        RunWithReconnectsAsync(worker, worker.SyncToHubAsync,
            new ReconnectCall("syncing changes to the hub", operationToken, pauseToken, new ReconnectLog(attempt.Plan, attempt.Step, attempt.Number, attempt.Tier)));

    /// <summary>
    /// Refreshes the worker's files from the hub for a step attempt, reconnecting and retrying when the connection drops. With
    /// <paramref name="changedOnly"/> (a caller that synced just before and ran nothing on the worker since), only the hub files
    /// that differ from the worker's are uploaded.
    /// </summary>
    internal Task RefreshFromHubWithReconnectAsync(StepAttempt attempt, IWorkerWorkspaceSession worker,
        CancellationToken operationToken, CancellationToken pauseToken, bool changedOnly = false) =>
        RunWithReconnectsAsync(worker, changedOnly ? worker.RefreshChangedFromHubAsync : worker.RefreshFromHubAsync,
            new ReconnectCall("refreshing from the hub", operationToken, pauseToken, new ReconnectLog(attempt.Plan, attempt.Step, attempt.Number, attempt.Tier)));

    private Task RunWithReconnectsAsync(IWorkerWorkspaceSession worker, Func<CancellationToken, Task> operation, ReconnectCall call) =>
        RunWithReconnectsAsync<bool>(worker, async token =>
        {
            await operation(token);
            return true;
        }, call);

    /// <summary>
    /// Runs a worker call. When the connection drops (as the call's ShouldReconnect decides, by default a transport
    /// failure), it waits through the reconnect pauses in turn, reconnects, and runs the call again, and gives up with the last
    /// failure when the pauses are used up. Long pauses are written to the run log when the call carries a log.
    /// </summary>
    internal async Task<T> RunWithReconnectsAsync<T>(IWorkerWorkspaceSession worker, Func<CancellationToken, Task<T>> operation, ReconnectCall call)
    {
        Func<Exception, CancellationToken, Task<bool>> shouldReconnect =
            call.ShouldReconnect ?? ((exception, _) => Task.FromResult(IsWorkerTransportFailure(exception)));
        Exception lastFailure;
        try
        {
            return await operation(call.OperationToken);
        }
        catch (Exception exception)
        {
            if (!await shouldReconnect(exception, call.PauseToken)) throw;
            lastFailure = exception;
        }

        foreach (TimeSpan pause in ReconnectPauses)
        {
            RecordReconnectWait(worker, call.Log, lastFailure, pause);
            _logger.LogWarning(lastFailure,
                "Worker {Machine} lost its connection while {Operation}; waiting {Delay} before reconnecting.",
                worker.Machine, call.Operation, Duration(pause));
            await DelayBeforeRetryAsync(pause, call.PauseToken);
            try
            {
                await worker.ReconnectAsync(call.OperationToken);
                return await operation(call.OperationToken);
            }
            catch (Exception exception)
            {
                if (!await shouldReconnect(exception, call.PauseToken)) throw;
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
