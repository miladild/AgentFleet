namespace AgentFleet;

/// <summary>
/// A round in which the model gave no verdict: its call failed or its workspace could not be staged before any check ran, so
/// the round never reaches the check.
/// </summary>
internal sealed partial class StepRunner
{
    private sealed partial class StepRun
    {
        /// <summary>
        /// A round with no verdict: a workspace that could not be staged, an environment problem, a failed call (another machine or
        /// a wait, without using an attempt), or a failure that costs a round. The round never reaches the check. An attempt that
        /// ended before any model was called, for a reason other than its workspace, parks the step at once and costs no round.
        /// </summary>
        private async Task<RoundResult> HandleNoVerdictAsync(RoundStart start, ModelAttemptResult model)
        {
            model.Workspace?.Dispose();
            if (model.NoModelCall && model.WorkspaceFailure is null)
            {
                Parking.ParkForNoModelCall(new StepAttempt(_plan, _step, start.Attempt, start.Tier), model.Machine, model.Failure);
                return RoundResult.StepStopped;
            }

            WorkChange failedAttemptChange = await Snapshots.ChangedFilesSinceAsync(_plan, model.WorkBefore, _cancellationToken);
            RoundOutcome failedRound = await Rounds.RecordClassifiedAsync(_plan, _step, start.Attempt, model,
                new RoundReport(model.Failure ?? string.Empty, false, failedAttemptChange.Files, new RoundPosition(_ladder.Rung, null, null)));
            FailureClass roundClass = failedRound.Class;
            if (model.WorkspaceFailure is { } workspaceFailure)
            {
                return await RecoverFailedStagingAsync(start, model, workspaceFailure) ? RoundResult.Continue : RoundResult.StepStopped;
            }

            if (roundClass == FailureClass.Environment)
            {
                Parking.ParkForEnvironment(new StepAttempt(_plan, _step, start.Attempt, start.Tier), model.ModelNode, model.Failure ?? "The model route failed with an environment error.",
                    "the selected model machine has a permission, security, or runtime problem");
                return RoundResult.StepStopped;
            }

            if (roundClass is FailureClass.Infra or FailureClass.Unknown)
            {
                // The hub's last try neither waits for the hub nor moves to a worker: the workers have had their tries.
                if (_hubLastTry)
                {
                    await UndoUncheckedWorkAsync(start, model, failedAttemptChange);
                    Parking.ParkForHubUnavailable(_plan, _step, $"its model call failed ({RunText.Summarize(model.Failure ?? "no reason was given")}).");
                    return RoundResult.StepStopped;
                }

                return await RecoverCallFailureAsync(start, model, roundClass);
            }

            // A failure that is neither a machine nor an environment problem and gave no verdict: it costs a round.
            return await ChargeRoundForFailureAsync(start, model);
        }

        // No round comes after the failed call of the hub's last try, so what it wrote would stay in the project without a check.
        private async Task UndoUncheckedWorkAsync(RoundStart start, ModelAttemptResult model, WorkChange change)
        {
            if (model.WorkBefore is not { } before || change.Files.Count == 0)
            {
                return;
            }

            WorkRestore restored = await Snapshots.RestoreToSnapshotAsync(_plan, before, _cancellationToken);
            string detail = restored.Refusal is { } refusal
                ? $"The hub's call failed before its work was checked, and its work could not be undone ({refusal})."
                : $"The hub's call failed before its work was checked, so its work was undone: {string.Join(", ", restored.Restored)}.";
            Store.AddEvent(_plan.Id, At(start, model).Scope.Event(RunEventKind.RoundRolledBack, detail)
                with { Node = model.ModelNode, FailureClass = "Unchecked", FilesChanged = restored.Restored.Count, ChangedFiles = restored.Restored });
        }

        private async Task<RoundResult> RecoverCallFailureAsync(RoundStart start, ModelAttemptResult model, FailureClass roundClass)
        {
            // The next message is about the check's output; a failed call only gives the failure to speak of
            // when there is nothing better, as for a first message that never reached a model.
            SetLastFailureWhenNothingBetter(model);
            return await RecoverFailedCallAsync(start, model, roundClass) ? RoundResult.Continue : RoundResult.StepStopped;
        }

        private async Task<RoundResult> ChargeRoundForFailureAsync(RoundStart start, ModelAttemptResult model)
        {
            SetLastFailureWhenNothingBetter(model);
            _ladder.RoundsInRung++;
            _ladder.RoundsTotal++;
            RepairDecision failedDecision = RepairLadder.Decide(_ladder.Rung, _ladder.RoundsInRung, Limits.RoundsPerRung, new RoundNoChange(false, string.Empty),
                _runner.HubRungAvailable(_step, _hub, _hubAllowed, model.ModelNode));
            if (failedDecision.Move != RepairMove.NextRound)
            {
                await MoveAsync(start, model, failedDecision);
                if (_chat.Over) _chat.Session = null;
            }

            return RoundResult.Continue;
        }

        private void SetLastFailureWhenNothingBetter(ModelAttemptResult model)
        {
            if (!Conversation.HasHistory && string.IsNullOrWhiteSpace(_lastFailure))
            {
                _lastFailure = model.Failure;
            }
        }

        /// <summary>
        /// A round whose worker workspace could not be staged: another machine of the same tier, or a wait, without using an
        /// attempt. False when the step was parked instead.
        /// </summary>
        private async Task<bool> RecoverFailedStagingAsync(RoundStart start, ModelAttemptResult model, string workspaceFailure)
        {
            if (model.ReroutableWorkspaceFailure)
            {
                _routing.FailedWorkspaces.Add(model.Machine ?? string.Empty);
                (string? alternate, string detail) = await Machines.SelectRetryMachineAsync(_plan, _step, start.Tier, _cancellationToken);
                if (alternate is not null && _routing.FailedWorkspaces.Contains(alternate))
                {
                    detail = $"{alternate} failed a moment ago too, so Fleet waits instead of moving between machines that are both down.";
                    alternate = null;
                }

                if (alternate is not null)
                {
                    _routing.WorkspaceOverride = alternate;
                    (_plan, _step) = _runner.KeepReplacementMachine(_plan, _step, alternate);
                    StepEventScope routedAt = StepEventScope.For(new StepAttempt(_plan, _step, start.Attempt, start.Tier), null, alternate, _ladder.Rung, start.Round);
                    Store.AddEvent(routedAt.PlanId, routedAt.Event(RunEventKind.RecoveryRouted, $"Worker staging failed before model tools or edits. {detail}")
                        with { Node = null });
                    return true;
                }

                _runner.GiveBackAttempt(_plan.Id, _step.Id, start.Attempt, Conversation);
                TimeSpan delay = Clock.TransientDelay(_routing.Waits);
                if (model.Machine is null)
                {
                    // No worker was ready, which says that its model does not answer. Its files can still go there with a borrowed model.
                    DateTimeOffset since = _routing.NoWorkerSince ??= Clock.UtcNow();
                    string worker = MachineAssignment.WorkspaceOrder(Services.Fleet!.Nodes, start.Tier).First().Node.Name;
                    var gone = new FailedAttempt(new StepAttempt(_plan, _step, start.Attempt, start.Tier), worker, worker);
                    if (await Machines.BorrowModelAsync(gone, since, _cancellationToken) is { } lender)
                    {
                        (_routing.ModelOverride, _routing.WorkspaceOverride) = (lender, worker);
                        _hubWrites &= lender == _hub;
                        return true;
                    }

                    delay = Machines.DelayUntilBorrowing(gone, since, delay);
                }

                int waitNumber = ++_routing.Waits;
                delay = Machines.DelayWithinRunDeadline(_plan, delay);
                StepEventScope waitAt = StepEventScope.For(new StepAttempt(_plan, _step, start.Attempt, start.Tier), null, model.Machine, _ladder.Rung, start.Round);
                Store.AddEvent(waitAt.PlanId, waitAt.Event(RunEventKind.Waiting,
                    $"Worker staging failed before model tools or edits ({RunText.Summarize(workspaceFailure)}). {detail} Waiting {MachineAssignment.Duration(delay)} (wait {waitNumber}) before retrying; this does not count as a model attempt."));
                await Machines.DelayBeforeRetryAsync(delay, _cancellationToken);
                _routing.FailedWorkspaces.Clear();
                return true;
            }

            Parking.ParkForEnvironment(new StepAttempt(_plan, _step, start.Attempt, start.Tier), model.Machine, workspaceFailure,
                "the selected worker workspace is not configured or could not be staged");
            return false;
        }

        /// <summary>
        /// A model call that failed because of a machine, or for a reason nobody knows: another model machine, or a wait,
        /// without using an attempt. False when the step was parked after too many unknown failures.
        /// </summary>
        private async Task<bool> RecoverFailedCallAsync(RoundStart start, ModelAttemptResult model, FailureClass roundClass)
        {
            int unknownFailures = Store.CountClassifiedRounds(_plan.Id, _step.Id, FailureClass.Unknown);
            if (roundClass == FailureClass.Unknown && unknownFailures >= 5)
            {
                Parking.ParkForUnknown(_plan, _step, start.Attempt, model.FailureException, model.Failure);
                return false;
            }

            if (roundClass == FailureClass.Infra && await TryRouteAroundFailedModelAsync(start, model))
            {
                return true;
            }

            _runner.GiveBackAttempt(_plan.Id, _step.Id, start.Attempt, Conversation);
            if (roundClass == FailureClass.Unknown)
            {
                await WaitBeforeUnknownFailureRetryAsync(start, model, unknownFailures);
                return true;
            }

            _routing.FailedModels.Clear();
            (_routing.ModelOverride, _routing.Waits, bool borrowed) = await Machines.WaitForInfrastructureRecoveryAsync(
                new FailedAttempt(new StepAttempt(_plan, _step, start.Attempt, start.Tier), model.ModelNode, model.Machine), model.Failure, _routing.Waits, _cancellationToken,
                allowRoute: !MachineAssignment.IsWorkerTransportFailure(model.FailureException));
            if (borrowed)
            {
                // The worker is not ready without its model, so it would not be chosen again for the files it holds.
                _routing.WorkspaceOverride ??= model.Machine;
            }

            return true;
        }

        /// <summary>True when another model machine was chosen for the next attempt.</summary>
        private async Task<bool> TryRouteAroundFailedModelAsync(RoundStart start, ModelAttemptResult model)
        {
            _routing.FailedModels.Add(model.ModelNode ?? string.Empty);
            if (MachineAssignment.IsWorkerTransportFailure(model.FailureException))
            {
                return false;
            }

            var failed = new FailedAttempt(new StepAttempt(_plan, _step, start.Attempt, start.Tier), model.ModelNode, model.Machine);
            if (_hubWrites)
            {
                _hubWrites = false;
                _routing.ModelOverride = null;
                Machines.RecordHeavyStepBackOnWorker(failed, model.Failure);
                return true;
            }

            string? route = await Machines.RouteFailedModelAsync(failed, _cancellationToken, recentlyFailed: _routing.FailedModels);
            if (route is null)
            {
                return false;
            }

            _routing.ModelOverride = route;
            return true;
        }

        private async Task WaitBeforeUnknownFailureRetryAsync(RoundStart start, ModelAttemptResult model, int unknownFailures)
        {
            TimeSpan delay = Machines.DelayWithinRunDeadline(_plan, TimeSpan.FromSeconds(20 * unknownFailures));
            string failedNode = model.ModelNode ?? "the selected model machine";
            StepEventScope unknownAt = new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model).ScopeAt(_ladder.Rung, start.Round);
            Store.AddEvent(unknownAt.PlanId, unknownAt.Event(RunEventKind.Waiting,
                    $"Unknown failure on {failedNode}: {RunText.Summarize(model.Failure ?? "unknown failure")}. Waiting at least {MachineAssignment.Duration(delay)} (unknown failure {unknownFailures} of 5) before retrying; this does not count as an attempt.")
                with { Node = model.ModelNode });
            await Machines.DelayBeforeRetryAsync(delay, _cancellationToken);
            _routing.FailedModels.Clear();
        }
    }
}
