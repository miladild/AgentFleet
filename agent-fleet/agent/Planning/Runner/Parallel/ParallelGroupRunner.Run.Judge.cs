namespace AgentFleet;

/// <summary>
/// The judging of the first attempts of a parallel group: each attempt either produced work to check, or it failed before that.
/// </summary>
internal sealed partial class ParallelGroupRunner
{
    private sealed partial class ParallelGroupRun
    {
        // Judges one first attempt and then lets go of its worker session, even when the judging throws.
        private async Task JudgeFirstAttemptAsync(int index, ModelAttemptResult attempt)
        {
            PlanStep step = _steps[index];
            try
            {
                if (!attempt.ShouldVerify)
                {
                    await RecoverFailedFirstAttemptAsync(step, attempt);
                }
                else
                {
                    await VerifyFirstAttemptAsync(step, attempt);
                }
            }
            finally
            {
                attempt.Workspace?.Dispose();
                _firstAttempts[index] = null;
            }
        }

        // A first attempt that produced no work to check: classify the failure, then either park the step, wait for
        // a machine to recover, or queue the step for a retry.
        private async Task RecoverFailedFirstAttemptAsync(PlanStep step, ModelAttemptResult attempt)
        {
            // An attempt that ended before any model was called, for a reason other than its workspace, meets the same reason
            // again: the step is parked at once and no round is recorded for it.
            if (attempt.NoModelCall && attempt.WorkspaceFailure is null)
            {
                _parking.ParkForNoModelCall(new StepAttempt(_plan, step, 1, step.Tier), attempt.Machine, attempt.Failure);
                _failedSteps.Add(step);
                return;
            }

            FailureClass failureClass = (await _rounds.RecordClassifiedAsync(_plan, step, 1, attempt,
                new RoundReport(attempt.Failure ?? string.Empty, false, (await _snapshots.ChangedFilesSinceAsync(_plan, attempt.WorkBefore, _cancellationToken)).Files,
                    new RoundPosition(RepairLadder.RequestedTierRung, null, null)))).Class;
            if (attempt.WorkspaceFailure is { } workspaceFailure)
            {
                await RecoverWorkspaceStagingFailureAsync(step, attempt, workspaceFailure);
                return;
            }

            if (failureClass == FailureClass.Environment)
            {
                _parking.ParkForEnvironment(new StepAttempt(_plan, step, 1, step.Tier), attempt.ModelNode, attempt.Failure ?? "The model route failed with an environment error.",
                    "the selected model machine has a permission, security, or runtime problem");
                _failedSteps.Add(step);
                return;
            }

            await RetryFailedModelCallAsync(step, attempt, failureClass);
        }

        // The worker could not stage the step's workspace, so no model tools or edits ran. Move the step to another
        // worker when one is available, or wait out the failure and try the same worker again.
        private async Task RecoverWorkspaceStagingFailureAsync(PlanStep step, ModelAttemptResult attempt, string workspaceFailure)
        {
            if (!attempt.ReroutableWorkspaceFailure)
            {
                _parking.ParkForEnvironment(new StepAttempt(_plan, step, 1, step.Tier), attempt.Machine, workspaceFailure,
                    "the selected worker workspace is not configured or could not be staged");
                _failedSteps.Add(step);
                return;
            }

            _store.Update(_plan.Id, current => current.WithStep(step.Id,
                currentStep => currentStep with { Attempts = Math.Min(currentStep.Attempts, 0) }));
            (string? alternate, string routeDetail) = await _machines.SelectRetryMachineAsync(_plan, step, step.Tier, _cancellationToken);
            if (alternate is not null)
            {
                if (step.Machine is not null)
                {
                    step = step with { Machine = alternate };
                    _store.Update(_plan.Id, current => current.WithStep(step.Id,
                        currentStep => currentStep with { Machine = alternate }));
                }
                _store.AddEvent(_plan.Id,
                    RunEvents.ForStep(step.Id, 1, step.Tier, RunEventKind.RecoveryRouted, $"Worker staging failed before model tools or edits. {routeDetail}")
                        with { WorkspaceNode = alternate });
                _retry.Add((step.Id, workspaceFailure, 1, null, alternate, attempt.Session));
            }
            else
            {
                int waitNumber = _store.CountWaitingEvents(_plan.Id, step.Id) + 1;
                TimeSpan delay = _machines.DelayWithinRunDeadline(_plan, _clock.TransientDelay(waitNumber - 1));
                _store.AddEvent(_plan.Id,
                    RunEvents.ForStep(step.Id, 1, step.Tier, RunEventKind.Waiting, $"Worker staging failed before model tools or edits ({RunText.Summarize(workspaceFailure)}). Waiting {MachineAssignment.Duration(delay)} (wait {waitNumber}) before retrying; this does not count as an attempt.")
                        with { Node = attempt.Machine, WorkspaceNode = attempt.Machine });
                await _machines.DelayBeforeRetryAsync(delay, _cancellationToken);
                _retry.Add((step.Id, workspaceFailure, 1, null, null, attempt.Session));
            }
        }

        // The model call failed before it produced a result. Infrastructure and unknown failures do not spend an attempt:
        // the step waits (or is moved to another model machine) and the attempt count is reset.
        private async Task RetryFailedModelCallAsync(PlanStep step, ModelAttemptResult attempt, FailureClass failureClass)
        {
            bool noAttemptSpent = failureClass is FailureClass.Infra or FailureClass.Unknown;
            string? modelOverride = null;
            if (noAttemptSpent)
            {
                _store.Update(_plan.Id, current => current.WithStep(step.Id,
                    currentStep => currentStep with { Attempts = Math.Min(currentStep.Attempts, 0) }));
                if (failureClass != FailureClass.Unknown)
                {
                    modelOverride = await ChooseModelAfterInfrastructureFailureAsync(step, attempt);
                }
                else if (!await WaitBeforeUnknownFailureRetryAsync(step, attempt))
                {
                    _failedSteps.Add(step);
                    return;
                }
            }

            _retry.Add((step.Id, attempt.Failure ?? "The model call did not complete.", noAttemptSpent ? 1 : 2, modelOverride, null, attempt.Session));
        }

        // The model machine for the retry: another one when the failure allows it, else the wait for the infrastructure to recover.
        private async Task<string?> ChooseModelAfterInfrastructureFailureAsync(PlanStep step, ModelAttemptResult attempt)
        {
            bool workerTransportFailure = MachineAssignment.IsWorkerTransportFailure(attempt.FailureException);
            string? modelOverride = workerTransportFailure
                ? null
                : await _machines.RouteFailedModelAsync(
                    new FailedAttempt(new StepAttempt(_plan, step, 1, step.Tier), attempt.ModelNode, attempt.Machine), _cancellationToken);
            if (modelOverride is not null)
            {
                return modelOverride;
            }

            (modelOverride, _, _) = await _machines.WaitForInfrastructureRecoveryAsync(
                new FailedAttempt(new StepAttempt(_plan, step, 1, step.Tier), attempt.ModelNode, attempt.Machine), attempt.Failure,
                _store.CountWaitingEvents(_plan.Id, step.Id), _cancellationToken, allowRoute: !workerTransportFailure);
            return modelOverride;
        }

        // Waits before retrying an unknown failure. False when there were too many of them and the step was parked instead.
        private async Task<bool> WaitBeforeUnknownFailureRetryAsync(PlanStep step, ModelAttemptResult attempt)
        {
            int unknownFailures = _store.CountClassifiedRounds(_plan.Id, step.Id, FailureClass.Unknown);
            if (unknownFailures >= 5)
            {
                _parking.ParkForUnknown(_plan, step, 1, attempt.FailureException, attempt.Failure);
                return false;
            }

            TimeSpan delay = _machines.DelayWithinRunDeadline(_plan, TimeSpan.FromSeconds(20 * unknownFailures));
            _store.AddEvent(_plan.Id,
                RunEvents.ForStep(step.Id, 1, step.Tier, RunEventKind.Waiting, $"Unknown failure on {attempt.ModelNode ?? "the selected model machine"}: {RunText.Summarize(attempt.Failure ?? "unknown failure")}. Waiting at least {MachineAssignment.Duration(delay)} (unknown failure {unknownFailures} of 5) before retrying; this does not count as an attempt.")
                    with { Node = attempt.ModelNode, ModelNode = attempt.ModelNode, WorkspaceNode = attempt.Machine });
            await _machines.DelayBeforeRetryAsync(delay, _cancellationToken);
            return true;
        }

        // The first attempt produced work: run the step's check. A passing check completes the step. A failing check is
        // queued for a retry in the same conversation, unless the failure is an environment problem that parks the step.
        private async Task VerifyFirstAttemptAsync(PlanStep step, ModelAttemptResult attempt)
        {
            StepCompletion check = await _completion.TryCompleteStepAsync(
                _plan.Id, step.Id, RunText.Summarize(attempt.Summary), _cancellationToken,
                new StepCompletionOptions(_startingState.FilesToCreate(_plan, step)));
            long? verification = _contexts.CheckResult(_plan, step, 1, check, RunText.ViaNode(attempt.Summary));
            await _rounds.RecordClassifiedAsync(_plan, step, 1, attempt,
                new RoundReport(check.Output ?? check.Message, check.Done, (await _snapshots.ChangedFilesSinceAsync(_plan, attempt.WorkBefore, _cancellationToken)).Files,
                    new RoundPosition(RepairLadder.RequestedTierRung, 1, null)));
            if (check.Done)
            {
                _store.AddEvent(_plan.Id,
                    RunEvents.ForStep(step.Id, 1, step.Tier, RunEventKind.CheckPassed, step.Verify is null ? "No automatic check for this step." : $"`{step.Verify}` passed."));
                _store.AddEvent(_plan.Id,
                    RunEvents.ForStep(step.Id, 1, step.Tier, RunEventKind.StepDone, _startingState.StepDoneDetail(_plan, step, 1, check.Restored, allowReview: false)));
                _contexts.StepDone(_plan, step, verification, RunText.ViaNode(attempt.Summary));
                // After the step-done note: the note reads the stray files from the starting state.
                _baselines.Forget(_plan.Id, step.Id);
                return;
            }

            string failure = _startingState.WithStrayNote(_plan, step, check.Output ?? check.Message);
            if (EnvironmentProblems.BlockReason(failure) is { } environmentReason)
            {
                _parking.ParkForEnvironment(new StepAttempt(_plan, step, 1, step.Tier), RunText.ViaNode(attempt.Summary), failure, environmentReason);
                _failedSteps.Add(step);
            }
            else
            {
                StepEventScope checkAt = StepEventScope.For(new StepAttempt(_plan, step, 1, step.Tier), null, null, RepairLadder.RequestedTierRung, 1);
                _store.AddEvent(checkAt.PlanId, checkAt.Event(RunEventKind.CheckFailed, failure));
                // The conversation that made the first attempt carries on: it is told what the check said. One whose round was ended
                // because the same tests kept failing after edits is not: the retry starts a new conversation in the same attempt.
                if (attempt.EditLoopEnded)
                {
                    _retry.Add((step.Id, failure, 1, null, null, null));
                }
                else
                {
                    _retry.Add((step.Id, failure, attempt.Session is { HasHistory: true } ? 1 : 2, null, null, attempt.Session));
                }
            }
        }
    }
}
