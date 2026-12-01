namespace AgentFleet;

// Which machines a step goes to next, and what happens to a round that a failing machine gave no verdict.
internal sealed partial class StepRunner
{
    /// <summary>Where the next call and the next workspace of a step go, and what failed lately.</summary>
    private sealed class StepRouting(string? modelOverride, string? workspaceOverride, int waits)
    {
        public string? ModelOverride { get; set; } = modelOverride;

        public string? WorkspaceOverride { get; set; } = workspaceOverride;

        public int Waits { get; set; } = waits;

        // Machines that failed since the step last waited or got an answer. A failed call may move to another machine at
        // once, but never to one that failed a moment ago: with the worker and the hub both down that would bounce between
        // them as fast as the refusals come back, instead of waiting.
        public HashSet<string> FailedModels { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> FailedWorkspaces { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A round whose worker workspace could not be staged: another machine of the same tier, or a wait, without using an
    /// attempt. GoesOn is false when the step was parked instead.
    /// </summary>
    private async Task<(bool GoesOn, PlanRecord Plan, PlanStep Step)> RecoverFailedStagingAsync(PlanRecord plan, PlanStep step, int attempt,
        string tier, ModelAttemptResult model, string workspaceFailure, StepRouting routing, IStepSession conversation, int rung, int round,
        CancellationToken cancellationToken)
    {
        if (model.ReroutableWorkspaceFailure)
        {
            routing.FailedWorkspaces.Add(model.Machine ?? string.Empty);
            (string? alternate, string detail) = await _machines.SelectRetryMachineAsync(plan, step, tier, cancellationToken);
            if (alternate is not null && routing.FailedWorkspaces.Contains(alternate))
            {
                detail = $"{alternate} failed a moment ago too, so Fleet waits instead of moving between machines that are both down.";
                alternate = null;
            }

            if (alternate is not null)
            {
                routing.WorkspaceOverride = alternate;
                (plan, step) = KeepReplacementMachine(plan, step, alternate);
                StepEventScope routedAt = StepEventScope.For(plan, step, attempt, tier, null, alternate, rung, round);
                _store.AddEvent(routedAt.PlanId, routedAt.Event(RunEventKind.RecoveryRouted, $"Worker staging failed before model tools or edits. {detail}")
                    with { Node = null });
                return (true, plan, step);
            }

            GiveBackAttempt(plan.Id, step.Id, attempt, conversation);
            int waitNumber = ++routing.Waits;
            TimeSpan delay = _clock.TransientDelay(waitNumber - 1);
            delay = _machines.DelayWithinRunDeadline(plan, delay);
            StepEventScope waitAt = StepEventScope.For(plan, step, attempt, tier, null, model.Machine, rung, round);
            _store.AddEvent(waitAt.PlanId, waitAt.Event(RunEventKind.Waiting,
                $"Worker staging failed before model tools or edits ({RunText.Summarize(workspaceFailure)}). {detail} Waiting {MachineAssignment.Duration(delay)} (wait {waitNumber}) before retrying; this does not count as a model attempt."));
            await _machines.DelayBeforeRetryAsync(delay, cancellationToken);
            routing.FailedWorkspaces.Clear();
            return (true, plan, step);
        }

        _parking.ParkForEnvironment(plan, step, attempt, tier, model.Machine, workspaceFailure,
            "the selected worker workspace is not configured or could not be staged");
        return (false, plan, step);
    }

    /// <summary>
    /// A model call that failed because of a machine, or for a reason nobody knows: another model machine, or a wait,
    /// without using an attempt. False when the step was parked after too many unknown failures.
    /// </summary>
    private async Task<bool> RecoverFailedCallAsync(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model,
        FailureClass roundClass, StepRouting routing, IStepSession conversation, int rung, int round, CancellationToken cancellationToken)
    {
        int unknownFailures = _store.CountClassifiedRounds(plan.Id, step.Id, FailureClass.Unknown);
        if (roundClass == FailureClass.Unknown && unknownFailures >= 5)
        {
            _parking.ParkForUnknown(plan, step, attempt, model.FailureException, model.Failure);
            return false;
        }

        if (roundClass == FailureClass.Infra)
        {
            routing.FailedModels.Add(model.ModelNode ?? string.Empty);
            string? route = MachineAssignment.IsWorkerTransportFailure(model.FailureException)
                ? null
                : await _machines.RouteFailedModelAsync(new FailedAttempt(plan, step, tier, attempt, model.ModelNode, model.Machine),
                    cancellationToken, recentlyFailed: routing.FailedModels);
            if (route is not null)
            {
                routing.ModelOverride = route;
                return true;
            }
        }

        GiveBackAttempt(plan.Id, step.Id, attempt, conversation);
        if (roundClass == FailureClass.Unknown)
        {
            TimeSpan delay = _machines.DelayWithinRunDeadline(plan, TimeSpan.FromSeconds(20 * unknownFailures));
            string failedNode = model.ModelNode ?? "the selected model machine";
            StepEventScope unknownAt = StepEventScope.Of(plan, step, attempt, tier, model, rung, round);
            _store.AddEvent(unknownAt.PlanId, unknownAt.Event(RunEventKind.Waiting,
                    $"Unknown failure on {failedNode}: {RunText.Summarize(model.Failure ?? "unknown failure")}. Waiting at least {MachineAssignment.Duration(delay)} (unknown failure {unknownFailures} of 5) before retrying; this does not count as an attempt.")
                with { Node = model.ModelNode });
            await _machines.DelayBeforeRetryAsync(delay, cancellationToken);
            routing.FailedModels.Clear();
            return true;
        }

        routing.FailedModels.Clear();
        (routing.ModelOverride, routing.Waits) = await _machines.WaitForInfrastructureRecoveryAsync(
            new FailedAttempt(plan, step, tier, attempt, model.ModelNode, model.Machine), model.Failure, routing.Waits, cancellationToken,
            allowRoute: !MachineAssignment.IsWorkerTransportFailure(model.FailureException));
        return true;
    }
}
