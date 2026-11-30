using System.Runtime.ExceptionServices;
using Renci.SshNet.Common;

namespace AgentFleet;

// Which machine runs a step: choosing, rerouting after a failure and waiting for one to come back; and copying a step's
// work between the hub and a worker, trying again when the connection drops. It keeps no per-run state. Everything it
// reads is either fixed at construction (the stores, the health monitor, the fleet settings) or a function the runner
// supplies and that is called at the moment it is needed, so a clock or delay a test replaces is seen here too.
internal sealed class MachineAssignment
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

    /// <summary>How often a long outage pause looks whether the machine is back.</summary>
    internal static readonly TimeSpan WakeCheckInterval = TimeSpan.FromMinutes(1);

    private readonly FleetPlanStore _store;
    private readonly ILogger _logger;
    private readonly FleetOptions? _fleetOptions;
    private readonly FleetHealthMonitor? _healthMonitor;
    private readonly IWorkerWorkspaceManager? _workerWorkspaces;
    private readonly Func<int, TimeSpan> _transientDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<PlanRecord, PlanStep, bool> _hubRescueAllowed;
    private readonly Func<PlanRecord, PlanStep, string?> _hubModeDeclineReason;

    public MachineAssignment(
        FleetPlanStore store,
        ILogger logger,
        FleetOptions? fleetOptions,
        FleetHealthMonitor? healthMonitor,
        IWorkerWorkspaceManager? workerWorkspaces,
        Func<int, TimeSpan> transientDelay,
        Func<TimeSpan, CancellationToken, Task> delayAsync,
        Func<DateTimeOffset> utcNow,
        Func<PlanRecord, PlanStep, bool> hubRescueAllowed,
        Func<PlanRecord, PlanStep, string?> hubModeDeclineReason)
    {
        _store = store;
        _logger = logger;
        _fleetOptions = fleetOptions;
        _healthMonitor = healthMonitor;
        _workerWorkspaces = workerWorkspaces;
        _transientDelay = transientDelay;
        _delayAsync = delayAsync;
        _utcNow = utcNow;
        _hubRescueAllowed = hubRescueAllowed;
        _hubModeDeclineReason = hubModeDeclineReason;
    }

    internal TimeSpan DelayWithinRunDeadline(PlanRecord plan, TimeSpan requested)
    {
        if (plan.RunDeadlineUtc is not { } deadline) return requested;
        TimeSpan remaining = deadline - _utcNow();
        if (remaining <= TimeSpan.Zero) return TimeSpan.Zero;
        return requested > remaining ? remaining : requested;
    }

    internal Task DelayBeforeRetryAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        _delayAsync(delay, cancellationToken);

    // A real small probe of a machine, the same one that follows an outage pause. A probe that fails to run is a probe that failed.
    private async Task<NodeHealthSnapshot> ProbeMachineAsync(string machine, CancellationToken cancellationToken)
    {
        try
        {
            return await _healthMonitor!.GetNodeAsync(machine, cancellationToken, forceProbe: true, forceInferenceProbe: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not probe model machine {Machine} during a plan outage wait.", machine);
            return new NodeHealthSnapshot(machine, string.Empty, false, false, false, DateTimeOffset.UtcNow, exception.Message);
        }
    }

    /// <summary>
    /// Waits out an outage pause. When the machine is down at the start of the pause (its probe says so), a long pause is cut into
    /// minutes and the machine is asked between them, so one that comes back two seconds in does not leave the step idle for
    /// fifteen minutes. A machine whose probe passes from the start (the real call failed, the probe did not) keeps the whole pause:
    /// asking it every minute would only hammer it. Returns the probe that ended the pause early, or null when all of it was waited.
    /// </summary>
    private async Task<NodeHealthSnapshot?> WaitUnlessItAnswersAsync(TimeSpan delay, string? machine, CancellationToken cancellationToken)
    {
        if (_healthMonitor is null || machine is null || delay <= WakeCheckInterval ||
            (await ProbeMachineAsync(machine, cancellationToken)).Ready)
        {
            await DelayBeforeRetryAsync(delay, cancellationToken);
            return null;
        }

        TimeSpan left = delay;
        while (left > WakeCheckInterval)
        {
            await DelayBeforeRetryAsync(WakeCheckInterval, cancellationToken);
            left -= WakeCheckInterval;
            NodeHealthSnapshot probe = await ProbeMachineAsync(machine, cancellationToken);
            if (probe.Ready)
            {
                return probe;
            }
        }

        await DelayBeforeRetryAsync(left, cancellationToken);
        return null;
    }

    internal async Task<(string? ModelOverride, int Waits)> WaitForInfrastructureRecoveryAsync(
        PlanRecord plan,
        PlanStep step,
        string tier,
        string? failedModel,
        string? workspace,
        int attempt,
        string? failure,
        int waits,
        CancellationToken cancellationToken,
        bool allowRoute = true)
    {
        while (true)
        {
            if (plan.RunDeadlineUtc is { } deadline && _utcNow() >= deadline)
                return (null, waits);

            int waitNumber = ++waits;
            TimeSpan delay = DelayWithinRunDeadline(plan, _transientDelay(waitNumber - 1));
            string failedNode = failedModel ?? "the selected model machine";
            _logger.LogWarning("Plan {PlanId} step {StepId}: infrastructure failure on {Machine}; waiting {Delay} without spending an attempt.",
                plan.Id, step.Id, failedNode, delay);
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.Waiting, tier, node: failedModel,
                detail: $"Infra failure on {failedNode}: {Summarize(failure ?? "unknown failure")}. Waiting {Duration(delay)} (wait {waitNumber}) before probing and retrying; this does not count as an attempt.",
                modelNode: failedModel, workspaceNode: workspace);
            NodeHealthSnapshot? early = await WaitUnlessItAnswersAsync(delay, failedModel, cancellationToken);

            if (plan.RunDeadlineUtc is { } runDeadline && _utcNow() >= runDeadline)
                return (null, waits);
            if (_healthMonitor is null || failedModel is null)
                return (null, waits);

            NodeHealthSnapshot probe = early ?? await ProbeMachineAsync(failedModel, cancellationToken);
            if (probe.Ready)
            {
                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.InferenceProbePassed, tier,
                    node: failedModel,
                    detail: early is null
                        ? $"A small inference probe passed on {failedModel}; retrying the model attempt now."
                        : $"{failedModel} answered a small inference probe again before the pause ({Duration(delay)}) was over; retrying the model attempt now.",
                    modelNode: failedModel, workspaceNode: workspace);
                return (failedModel, waits);
            }

            if (plan.RunDeadlineUtc is { } afterProbeDeadline && _utcNow() >= afterProbeDeadline)
                return (null, waits);
            if (allowRoute)
            {
                string? route = await RouteFailedModelAsync(plan, step, tier, failedModel, workspace, attempt, cancellationToken);
                if (route is not null) return (route, waits);
            }
        }
    }

    internal async Task<string?> RouteFailedModelAsync(
        PlanRecord plan,
        PlanStep step,
        string tier,
        string? failedModel,
        string? workspace,
        int attempt,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? recentlyFailed = null)
    {
        (string? alternate, string detail) = await SelectRetryMachineAsync(
            plan, step, tier, cancellationToken, modelRoute: true);
        if (alternate is not null && recentlyFailed?.Contains(alternate) == true)
        {
            alternate = null;
        }

        if (alternate is not null)
        {
            RecordModelRecoveryRoute(plan, step, tier, attempt, alternate, workspace,
                $"Model recovery moved from {failedModel ?? "the selected model machine"} to {alternate}. {detail}");
            return alternate;
        }

        if (_fleetOptions is null || _healthMonitor is null)
        {
            return null;
        }

        FleetNodeDefinition? hub = _fleetOptions.Nodes.SingleOrDefault(node => node.Fallback);
        if (hub is null || string.Equals(hub.Name, failedModel, StringComparison.OrdinalIgnoreCase) || recentlyFailed?.Contains(hub.Name) == true) return null;
        if (!_hubRescueAllowed(plan, step))
        {
            if (_hubModeDeclineReason(plan, step) is { } reason)
                _logger.LogInformation("Plan {PlanId} step {StepId}: {Reason}", plan.Id, step.Id, reason);
            return null;
        }

        try
        {
            NodeHealthSnapshot health = await _healthMonitor.GetNodeAsync(hub.Name, cancellationToken,
                forceProbe: true, forceInferenceProbe: true);
            if (!health.Ready) return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not check hub model {Machine} for plan {PlanId} step {StepId}.", hub.Name, plan.Id, step.Id);
            return null;
        }

        string hubDetail = $"Model recovery moved from {failedModel ?? "the selected model machine"} to {hub.Name}. No ready same-tier model alternate was available; recovery scope allows the hub model and inference is ready. The worker workspace remains on {workspace ?? "the selected worker"}.";
        RecordModelRecoveryRoute(plan, step, tier, attempt, hub.Name, workspace, hubDetail);
        return hub.Name;
    }

    private void RecordModelRecoveryRoute(PlanRecord plan, PlanStep step, string tier, int attempt,
        string model, string? workspace, string detail) =>
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RecoveryRouted, tier,
            node: model, detail: detail, modelNode: model, workspaceNode: workspace);

    internal static string? ModelMachineFor(
        FleetMode? mode,
        string? explicitlyPinnedMachine,
        string? workspaceMachine,
        string? aggressiveHubMachine) =>
        explicitlyPinnedMachine ?? (mode == FleetMode.Aggressive ? aggressiveHubMachine : workspaceMachine);

    internal async Task<(string? Machine, string Detail)> SelectRetryMachineAsync(
        PlanRecord plan,
        PlanStep step,
        string tier,
        CancellationToken cancellationToken,
        bool modelRoute = false)
    {
        if (_fleetOptions is null || _healthMonitor is null)
        {
            return (null, $"No alternate machine could be checked; normal routing will retry at the requested {tier} tier.");
        }

        PlanRunEvent[] history = (_store.Get(plan.Id)?.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id &&
                (runEvent.Kind is RunEventKind.AttemptStarted or RunEventKind.AttemptEnded or RunEventKind.ModelFailed or RunEventKind.WorkspaceFailed or RunEventKind.WorkspaceStaged or RunEventKind.WorkspaceSynced) &&
                !string.IsNullOrWhiteSpace(modelRoute ? runEvent.ModelNode ?? runEvent.Node : runEvent.WorkspaceNode ?? runEvent.Node))
            .ToArray();
        if (history.Length == 0)
        {
            return (null, $"The previous attempt did not reach a machine that can be identified; normal routing will retry at the requested {tier} tier.");
        }

        var tried = history.Select(runEvent => modelRoute ? runEvent.ModelNode ?? runEvent.Node! : runEvent.WorkspaceNode ?? runEvent.Node!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? previous = modelRoute
            ? history.LastOrDefault()?.ModelNode ?? history.LastOrDefault()?.Node
            : history.LastOrDefault()?.WorkspaceNode ?? history.LastOrDefault()?.Node;
        FleetNodeDefinition[] textNodes = _fleetOptions.Nodes.Where(node => !node.Vision &&
            !string.Equals(node.Name, "hub", StringComparison.OrdinalIgnoreCase) &&
            (_workerWorkspaces is null || modelRoute || node.Workspace is not null) &&
            (_workerWorkspaces is null || string.Equals(node.Tier, tier, StringComparison.OrdinalIgnoreCase))).ToArray();
        FleetNodeDefinition[] untried = OrderRetryCandidates(textNodes.Where(node => !tried.Contains(node.Name)), tier);
        FleetNodeDefinition[] candidates = untried.Concat(OrderRetryCandidates(
                textNodes.Where(node => tried.Contains(node.Name) && !string.Equals(node.Name, previous, StringComparison.OrdinalIgnoreCase)), tier))
            .DistinctBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (FleetNodeDefinition candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if ((await _healthMonitor.GetNodeAsync(candidate.Name, cancellationToken, forceProbe: true,
                    forceInferenceProbe: modelRoute)).Ready)
                {
                    string source = previous is null ? "the previous attempt" : $"{previous}'s previous attempt";
                    return (candidate.Name,
                        $"Automatic retry moved to {candidate.Name} after {source} did not complete successfully; the requested {tier} task tier is unchanged.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Could not check retry machine {Machine} for plan {PlanId} step {StepId}.", candidate.Name, plan.Id, step.Id);
            }
        }

        string unavailable = candidates.Length == 0
            ? "no different configured text machine exists"
            : "no different text machine is ready";
        string previousRoute = previous is null ? "the previous attempt" : previous;
        return (null,
            $"Automatic retry could not move off {previousRoute}: {unavailable}. Normal routing will retry at the requested {tier} tier.");
    }

    private static FleetNodeDefinition[] OrderRetryCandidates(IEnumerable<FleetNodeDefinition> nodes, string tier) =>
        nodes.OrderByDescending(node => node.Fallback)
            .ThenByDescending(node => string.Equals(node.Tier, tier, StringComparison.OrdinalIgnoreCase))
            .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    internal async Task<string> SelectWorkspaceMachineAsync(PlanRecord plan, PlanStep step, string tier, CancellationToken cancellationToken)
    {
        if (_fleetOptions is null || _healthMonitor is null)
        {
            throw new InvalidOperationException("Worker workspace unavailable: worker health is not configured.");
        }

        FleetNodeDefinition[] candidates = WorkspaceCandidates(tier);
        // A tier with no worker workspace at all (the hub never has one) borrows the nearest tier that has one. A tier
        // whose workers exist but are not ready is still refused, so the step waits for its own machine as before.
        string[] tiers = WorkerWorkspaceManager.HasOwnWorkspaceWorker(_fleetOptions.Nodes, tier) ? [tier] : [tier, .. NearestTiersFirst(tier)];
        foreach (string candidateTier in tiers)
        {
            foreach (FleetNodeDefinition candidate in candidateTier == tier ? candidates : WorkspaceCandidates(candidateTier))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((await _healthMonitor.GetNodeAsync(candidate.Name, cancellationToken, forceProbe: true)).Ready)
                {
                    string detail = candidateTier == tier
                        ? $"Selected {candidate.Name}: its worker workspace is configured and ready; task tier remains {tier}."
                        : $"Selected {candidate.Name}: no {tier} worker has a configured workspace, so the nearest tier ({candidateTier}) is used; task tier remains {tier}.";
                    _store.AddEvent(plan.Id, step.Id, null, RunEventKind.MachineSelected, tier,
                        null, detail, modelNode: null, workspaceNode: candidate.Name);
                    return candidate.Name;
                }
            }
        }

        string reason = candidates.Length == 0
            ? $"no worker has a configured workspace for the {tier} tier"
            : $"no configured {tier} worker is ready";
        throw new InvalidOperationException($"Worker workspace unavailable: {reason} for step {step.Id} ({step.Title}).");
    }

    private FleetNodeDefinition[] WorkspaceCandidates(string tier) =>
        _fleetOptions!.Nodes
            .Where(node => WorkerWorkspaceManager.IsWorkspaceWorker(node, tier))
            .OrderByDescending(node => node.Fallback)
            .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    // The tiers above the requested one, nearest first, then the tiers below it, nearest first.
    private static string[] NearestTiersFirst(string tier)
    {
        string[] ascending = [FleetTiers.Light, FleetTiers.Standard, FleetTiers.Heavy];
        int index = Array.FindIndex(ascending, candidate => string.Equals(candidate, tier, StringComparison.OrdinalIgnoreCase));
        if (index < 0) return [];
        return [.. ascending.Skip(index + 1), .. ascending.Take(index).Reverse()];
    }

    internal static bool IsWorkerSelectionTemporarilyUnavailable(string message) =>
        message.Contains("worker is ready", StringComparison.OrdinalIgnoreCase) &&
        message.Contains("no configured", StringComparison.OrdinalIgnoreCase);

    internal static string Duration(TimeSpan delay) =>
        delay.TotalMinutes >= 1 ? $"{delay.TotalMinutes:0} minute{(delay.TotalMinutes >= 1.5 ? "s" : string.Empty)}" : $"{delay.TotalSeconds:0} seconds";

    private static string Summarize(string text) => PlanRunner.Summarize(text);

    // The worker project's files go back to the hub after a check, whether it passed or failed (or was killed).
    internal async Task SyncCheckedWorkspaceAsync(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine,
        string? modelNode, IWorkerWorkspaceSession workspace, CancellationToken cancellationToken)
    {
        await SyncToHubWithReconnectAsync(plan, step, attempt, workspace, cancellationToken, cancellationToken);
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.WorkspaceSynced, tier, machine,
            "Synced the worker project after verification; the checked changes are now in the hub checkout.",
            modelNode: modelNode, workspaceNode: machine);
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

    internal async Task<T> RunWithReconnectsAsync<T>(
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

    internal static async Task<bool> IsWorkerCheckTransportFailureAsync(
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

    internal static bool IsWorkerTransportFailure(Exception? exception)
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

    /// <summary>
    /// A failure of the network or a machine rather than of the model's work: nothing answered, the connection
    /// broke, or Ollama said it was overloaded or down. Worth waiting for; a bad answer is not.
    /// </summary>
    internal static bool IsTransient(Exception exception)
        => PlanFailure.IsInfrastructure(exception);

    // 30 s, 1, 2, 4 and 8 minutes, then every 15 minutes, with jitter to spread retries.
    internal static TimeSpan DefaultTransientDelay(int wait) =>
        TimeSpan.FromTicks(Math.Min(
            TimeSpan.FromMinutes(15).Ticks,
            (long)(TimeSpan.FromSeconds(Math.Min(30 * Math.Pow(2, wait), 15 * 60)).Ticks * (0.8 + Random.Shared.NextDouble() * 0.4))));
}
