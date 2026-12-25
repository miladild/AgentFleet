namespace AgentFleet;

/// <summary>Waits out a machine outage during a step, probing the machine as the wait runs so a recovered machine is used sooner.</summary>
internal sealed partial class MachineAssignment
{
    /// <summary>How often a long outage pause looks whether the machine is back.</summary>
    internal static readonly TimeSpan WakeCheckInterval = TimeSpan.FromMinutes(1);

    // A real small probe of a machine, the same one that follows an outage pause. A probe that fails to run is a probe that failed.
    private async Task<NodeHealthSnapshot> ProbeMachineAsync(string machine, CancellationToken cancellationToken)
    {
        try
        {
            return await _services.Health!.GetNodeAsync(machine, cancellationToken, forceProbe: true, forceInferenceProbe: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not probe model machine {Machine} for a plan step.", machine);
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
        if (_services.Health is null || machine is null || delay <= WakeCheckInterval ||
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

    /// <summary>
    /// Waits out infrastructure failures of the failed model, one pause at a time, until the model answers a small probe again,
    /// a model route is found (when <paramref name="allowRoute"/> is set), or the run deadline passes. A step that waited as long as
    /// limits.modelWaitMinutes borrows another machine's model, when it may and one is ready. Returns the model to use, the wait count
    /// so far and whether the model is borrowed; a null model means the step gives up on this model.
    /// </summary>
    internal async Task<(string? ModelOverride, int Waits, bool Borrowed)> WaitForInfrastructureRecoveryAsync(
        FailedAttempt failed,
        string? failure,
        int waits,
        CancellationToken cancellationToken,
        bool allowRoute = true)
    {
        DateTimeOffset goneSince = _clock.UtcNow();
        while (!DeadlinePassed(failed.Attempt.Plan))
        {
            if (allowRoute && await BorrowModelAsync(failed, goneSince, cancellationToken) is { } borrowed)
            {
                return (borrowed, waits, true);
            }

            int waitNumber = ++waits;
            TimeSpan delay = _clock.TransientDelay(waitNumber - 1);
            if (allowRoute)
            {
                delay = DelayUntilBorrowing(failed, goneSince, delay);
            }

            delay = DelayWithinRunDeadline(failed.Attempt.Plan, delay);
            AnnounceInfrastructureWait(failed, failure, delay, waitNumber);
            NodeHealthSnapshot? early = await WaitUnlessItAnswersAsync(delay, failed.FailedModel, cancellationToken);
            if (DeadlinePassed(failed.Attempt.Plan) || _services.Health is null || failed.FailedModel is null)
            {
                break;
            }

            NodeHealthSnapshot probe = early ?? await ProbeMachineAsync(failed.FailedModel, cancellationToken);
            if (probe.Ready)
            {
                RecordInferenceProbePassed(failed, early, delay);
                return (failed.FailedModel, waits, false);
            }

            if (allowRoute && !DeadlinePassed(failed.Attempt.Plan))
            {
                string? route = await RouteFailedModelAsync(failed, cancellationToken);
                if (route is not null)
                {
                    return (route, waits, false);
                }
            }
        }

        return (null, waits, false);
    }

    private bool DeadlinePassed(PlanRecord plan) =>
        plan.RunDeadlineUtc is { } deadline && _clock.UtcNow() >= deadline;

    private void AnnounceInfrastructureWait(FailedAttempt failed, string? failure, TimeSpan delay, int waitNumber)
    {
        string failedNode = failed.FailedNodeName;
        _logger.LogWarning("Plan {PlanId} step {StepId}: infrastructure failure on {Machine}; waiting {Delay} without spending an attempt.",
            failed.Attempt.Plan.Id, failed.Attempt.Step.Id, failedNode, delay);
        _store.AddEvent(failed.Attempt.Plan.Id,
            RunEvents.ForStep(failed.Attempt.Step.Id, failed.Attempt.Number, failed.Attempt.Tier, RunEventKind.Waiting, $"Infra failure on {failedNode}: {RunText.Summarize(failure ?? "unknown failure")}. Waiting {Duration(delay)} (wait {waitNumber}) before probing and retrying; this does not count as an attempt.{EngineNote(failed.FailedModel)}")
                with { Node = failed.FailedModel, ModelNode = failed.FailedModel, WorkspaceNode = failed.Workspace });
    }

    // What the machine's engine last said about its model, when that explains the wait: the engine is loading its model, or is answering
    // other requests. Empty for any other machine and for a model that is loaded and idle. Numbers only, never text from the engine.
    private string EngineNote(string? machine) =>
        machine is not null && _services.Health is { } health && health.TryGetEngineState(machine, out EngineState? state)
            ? state.Activity switch
            {
                EngineActivity.Loading => $" {health.EngineNameOf(machine)} says it is loading its model.",
                EngineActivity.Busy when state.Running is { } running => $" {health.EngineNameOf(machine)} is answering another request ({running} running, {state.Waiting ?? 0} waiting).",
                EngineActivity.Busy => $" {health.EngineNameOf(machine)} is answering another request.",
                _ => string.Empty
            }
            : string.Empty;

    private void RecordInferenceProbePassed(FailedAttempt failed, NodeHealthSnapshot? early, TimeSpan delay) =>
        _store.AddEvent(failed.Attempt.Plan.Id, RunEvents.ForStep(failed.Attempt.Step.Id, failed.Attempt.Number, failed.Attempt.Tier, RunEventKind.InferenceProbePassed, early is null
                ? $"A small inference probe passed on {failed.FailedModel}; retrying the model attempt now."
                : $"{failed.FailedModel} answered a small inference probe again before the pause ({Duration(delay)}) was over; retrying the model attempt now.") with { Node = failed.FailedModel, ModelNode = failed.FailedModel, WorkspaceNode = failed.Workspace });
}
