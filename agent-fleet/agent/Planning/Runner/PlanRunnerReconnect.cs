using System.Runtime.ExceptionServices;
using Renci.SshNet.Common;

namespace AgentFleet;

// Copying work between the hub and a worker, trying again when the connection drops.
internal sealed partial class PlanRunner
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

    private static bool IsWorkerTransportFailure(Exception? exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is Renci.SshNet.Common.SshAuthenticationException)
            {
                return false;
            }

            if (current is Renci.SshNet.Common.SshConnectionException or Renci.SshNet.Common.SshOperationTimeoutException or
                SshException or System.Net.Sockets.SocketException or TimeoutException)
            {
                return true;
            }
        }

        return false;
    }

    // The worker project's files go back to the hub after a check, whether it passed or failed (or was killed).
    private async Task SyncCheckedWorkspaceAsync(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model,
        IWorkerWorkspaceSession workspace, CancellationToken cancellationToken)
    {
        await SyncToHubWithReconnectAsync(plan, step, attempt, workspace, cancellationToken, cancellationToken);
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.WorkspaceSynced, tier, model.Machine,
            "Synced the worker project after verification; the checked changes are now in the hub checkout.",
            modelNode: model.ModelNode, workspaceNode: model.Machine);
    }

    internal Task SyncToHubWithReconnectAsync(IWorkerWorkspaceSession worker, CancellationToken cancellationToken) =>
        RunWithReconnectsAsync(worker, worker.SyncToHubAsync, "syncing changes to the hub", cancellationToken, cancellationToken);

    internal Task SyncToHubWithReconnectAsync(PlanRecord plan, PlanStep step, int attempt, IWorkerWorkspaceSession worker,
        CancellationToken operationToken, CancellationToken pauseToken) =>
        RunWithReconnectsAsync(worker, worker.SyncToHubAsync, "syncing changes to the hub", operationToken, pauseToken,
            plan, step, attempt, step.Tier);

    internal Task RefreshFromHubWithReconnectAsync(IWorkerWorkspaceSession worker, CancellationToken cancellationToken) =>
        RunWithReconnectsAsync(worker, worker.RefreshFromHubAsync, "refreshing from the hub", cancellationToken, cancellationToken);

    internal Task RefreshFromHubWithReconnectAsync(PlanRecord plan, PlanStep step, int attempt, IWorkerWorkspaceSession worker,
        CancellationToken operationToken, CancellationToken pauseToken) =>
        RunWithReconnectsAsync(worker, worker.RefreshFromHubAsync, "refreshing from the hub", operationToken, pauseToken,
            plan, step, attempt, step.Tier);

    private Task RunWithReconnectsAsync(
        IWorkerWorkspaceSession worker,
        Func<CancellationToken, Task> operation,
        string operationName,
        CancellationToken operationToken,
        CancellationToken pauseToken,
        PlanRecord? plan = null,
        PlanStep? step = null,
        int? attempt = null,
        string? tier = null)
    {
        return RunWithReconnectsAsync<bool>(worker, async token =>
        {
            await operation(token);
            return true;
        }, operationName, operationToken, pauseToken, plan, step, attempt, tier);
    }

    private async Task<T> RunWithReconnectsAsync<T>(
        IWorkerWorkspaceSession worker,
        Func<CancellationToken, Task<T>> operation,
        string operationName,
        CancellationToken operationToken,
        CancellationToken pauseToken,
        PlanRecord? plan = null,
        PlanStep? step = null,
        int? attempt = null,
        string? tier = null,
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
            if (pause >= TimeSpan.FromMinutes(1) && plan is not null && step is not null)
            {
                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.Waiting, tier, node: worker.Machine,
                    detail: $"Worker {worker.Machine} is unreachable ({Summarize(lastFailure.Message)}); waiting {Duration(pause)} before reconnecting. The worker keeps this step's edits; nothing is lost.",
                    modelNode: worker.Machine, workspaceNode: worker.Machine);
            }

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

    private static async Task<bool> IsWorkerCheckTransportFailureAsync(
        Exception exception, IWorkerWorkspaceSession workspace, CancellationToken cancellationToken)
    {
        bool commandTimedOut = false;
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is WorkerCommandTimeoutException)
            {
                commandTimedOut = true;
                break;
            }
        }

        return commandTimedOut
            ? !await workspace.AnswersAsync(cancellationToken)
            : IsWorkerTransportFailure(exception);
    }

    /// <summary>
    /// A failure of the network or a machine rather than of the model's work: nothing answered, the connection
    /// broke, or Ollama said it was overloaded or down. Worth waiting for; a bad answer is not.
    /// </summary>
    internal static bool IsTransient(Exception exception)
        => PlanFailure.IsInfrastructure(exception);

    // 30 s, 1, 2, 4 and 8 minutes, then every 15 minutes, with jitter to spread retries.
    private static TimeSpan DefaultTransientDelay(int wait) =>
        TimeSpan.FromTicks(Math.Min(
            TimeSpan.FromMinutes(15).Ticks,
            (long)(TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, wait), 15 * 60)).Ticks * (0.8 + Random.Shared.NextDouble() * 0.4))));

    private static string Duration(TimeSpan delay) =>
        delay.TotalMinutes >= 1 ? $"{delay.TotalMinutes:0} minute{(delay.TotalMinutes >= 1.5 ? "s" : string.Empty)}" : $"{delay.TotalSeconds:0} seconds";
}
