namespace AgentFleet;

/// <summary>
/// The rest of a round that gave a verdict: a failed check, the charge to the rung, the ruling on a test, and the
/// next move.
/// </summary>
internal sealed partial class StepRunner
{
    private sealed partial class StepRun
    {
        /// <summary>
        /// A check that failed: the feedback the next round gets, an environment problem (a replacement machine, or a park), the
        /// check-failed event, and the best state kept or the round undone. Returns how the round ends when it ends here (the step
        /// stops, or goes on without charging the round), and null when the round goes on to be charged and ruled on.
        /// </summary>
        private async Task<RoundResult?> HandleFailedCheckAsync(RoundStart start, ModelAttemptResult model, JudgedRound judged)
        {
            _lastFailure = ComposeRoundFailure(judged.Result, judged.Check);

            if (EnvironmentProblems.BlockReason(_lastFailure) is { } environmentReason)
            {
                if (EnvironmentProblems.IsToolchainIssue(environmentReason) && await TryMoveToolchainFailureAsync(start))
                {
                    return RoundResult.Continue;
                }

                Parking.ParkForEnvironment(new StepAttempt(_plan, _step, start.Attempt, start.Tier), model.ModelNode, _lastFailure, environmentReason);
                return RoundResult.StepStopped;
            }

            RecordFailedCheck(start, model, judged);
            _plan = Store.Get(_plan.Id)!;

            await KeepBestOrRollBackAsync(start, model, judged);
            return null;
        }

        /// <summary>
        /// A worker whose toolchain cannot run the check moves to another machine. True when it moved; false when no other machine
        /// is free, so the step is parked as an environment problem instead.
        /// </summary>
        private async Task<bool> TryMoveToolchainFailureAsync(RoundStart start)
        {
            (string? alternate, string detail) = await Machines.SelectRetryMachineAsync(_plan, _step, start.Tier, _cancellationToken);
            if (alternate is null)
            {
                return false;
            }

            _routing.WorkspaceOverride = alternate;
            (_plan, _step) = _runner.KeepReplacementMachine(_plan, _step, alternate);
            Store.AddEvent(_plan.Id,
                RunEvents.ForStep(_step.Id, start.Attempt, start.Tier, RunEventKind.RecoveryRouted, $"The worker check reported a missing or incompatible runtime. {detail}")
                    with { WorkspaceNode = alternate, Rung = _ladder.Rung, Round = start.Round });

            // The conversation so far was held on a machine whose toolchain cannot run the check: start
            // a new one on the replacement, with what was tried. The round is in the log, so it counts.
            _ladder.RoundsInRung++;
            _ladder.RoundsTotal++;
            _chat.Session = null;
            _chat.Over = true;
            return true;
        }

        private void RecordFailedCheck(RoundStart start, ModelAttemptResult model, JudgedRound judged)
        {
            CheckedRound checkedRound = judged.Check.Checked;
            StepEventScope checkAt = StepEventScope.For(new StepAttempt(_plan, _step, start.Attempt, start.Tier), model.ModelNode, model.Machine, _ladder.Rung, start.Round);
            Store.AddEvent(checkAt.PlanId, checkAt.Event(
                _step.Id == _plan.Steps.Max(candidate => candidate.Id) ? RunEventKind.FinalValidationFailed : RunEventKind.CheckFailed,
                _lastFailure ?? string.Empty)
                with { OutcomeClass = CheckOutcomeName(judged.Result, checkedRound.TimedOut), Seconds = checkedRound.Seconds });
        }

        /// <summary>What the next round is told about a failed one: the check output, with the notes and hints that apply.</summary>
        private string ComposeRoundFailure(StepCompletion result, RoundCheck check)
        {
            CheckedRound checkedRound = check.Checked;
            string lastFailure = StartingState.WithStrayNote(_plan, _step, result.Output ?? result.Message);
            if (check.RestoredNow.Count > 0) lastFailure = $"{FrozenTestKeeper.RestoredNote(check.RestoredNow)}\n\n{lastFailure}";
            if (checkedRound.Note is not null)
            {
                lastFailure = $"{lastFailure}\n\n{checkedRound.Note}";
            }
            if (checkedRound.TypecheckNote is not null && !result.Done)
            {
                lastFailure = $"{lastFailure}\n\n{checkedRound.TypecheckNote}";
            }
            if (!result.Done && FailureHints.For(result.Output ?? result.Message, _plan.WorkingDirectory) is { } failureHint)
            {
                lastFailure = $"{lastFailure}\n\n{failureHint}";
            }

            return lastFailure;
        }

        /// <summary>Keeps the best state of a step, or undoes a round that left it worse. Sets the best state, the rollback note and the failure.</summary>
        private async Task KeepBestOrRollBackAsync(RoundStart start, ModelAttemptResult model, JudgedRound judged)
        {
            // The best state the project has been in so far is kept; a round that leaves it worse is undone before the
            // next one, so a repair loop cannot end up further from passing than it has been. A round whose own check passed
            // is left out: an extra round it was given (the whole-project check, debugging output) puts a message in its
            // completion, and that message is not a check output, so its failures are not a score the round can be judged by.
            if (judged.CheckPassed || judged.Change.After is not { } after ||
                RoundScore.Of(judged.Outcome.Signature, judged.Result.Output ?? judged.Result.Message) is not { } score)
            {
                _rollback = null;
                return;
            }

            if (_best is null || !score.IsWorseThan(_best.Score))
            {
                _best = new StepCheckpoint(_ladder.Rung, start.Round, score, judged.Outcome.Signature.Value, judged.Outcome.Signature.Items, _lastFailure, after);
                _rollback = null;
                return;
            }

            StepCheckpoint best = _best;
            RollbackNote? rollback = await _runner.RollBackAsync(At(start, model), score, judged.Outcome, best, _cancellationToken);
            _rollback = rollback;
            _lastFailure = rollback is null ? _lastFailure : best.Output;
        }

        /// <summary>
        /// Charges a round that was judged to the rung. A round that left fewer failing names than any before it is progress and is
        /// not charged; a round whose check was infrastructure is charged only past the attempt's allowance; the rest use the rung's rounds.
        /// </summary>
        private void ChargeRound(RoundStart start, JudgedRound judged)
        {
            _lastRound = judged.Outcome;
            _lastCheckOutput = judged.Result.Output ?? judged.Result.Message;
            // A round that left fewer failing names than any round before it is progress, and progress is not charged to
            // the rung (RepairLadder.Improved): the step climbs when rounds stop paying off, not because it used three.
            int? failingNow = judged.Outcome.Signature.Items.Count > 0 ? judged.Outcome.Signature.Items.Count : null;
            bool improved = RepairLadder.Improved(failingNow, _bestFailing);
            if (failingNow is { } countNow && (_bestFailing is null || countNow < _bestFailing))
            {
                _bestFailing = countNow;
            }

            if (improved)
            {
                Logger.LogInformation(
                    "Plan {PlanId} step {StepId} round {Round} left {Failing} failing, fewer than before: it does not use up the rung's rounds.",
                    _plan.Id, _step.Id, start.Round, failingNow);
            }
            else if (!judged.ExtraRound)
            {
                // A round whose check hit the time limit, a crash or an open handle says little about the work: a few per attempt
                // are not charged to the rung, so the ladder does not climb for what the environment did.
                if (judged.StuckInfra && _chat.UnchargedRounds < Harness.StuckUnchargedRoundsPerAttempt)
                {
                    _chat.UnchargedRounds++;
                }
                else
                {
                    _ladder.RoundsInRung++;
                }
            }

            _ladder.RoundsTotal++;
        }

        // An independent model may rule on a test. A corrected test gives the rung its rounds back.
        private async Task RuleOnRoundAsync(RoundStart start, ModelAttemptResult model, JudgedRound judged)
        {
            var round = new LadderRound(new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model), _ladder.Rung, start.Round);
            (TestRulingOutcome ruling, _plan) = await TestRulings.ArbitrateRoundAsync(_rulings, round, judged.Change.Files, judged.Result, _cancellationToken);

            if (ruling.TestCorrected)
            {
                // A checkpoint taken before the correction holds the old test, and undoing a later round would put it back.
                _ladder.RoundsInRung = 0;
                _best = null;
            }

            // A correction that passes the check is verified by the next round without asking the step's model anything.
            _verifyOnly = ruling.PassesNow;
            if (_rulings.Note is not null) _lastFailure = _rulings.Lead(_lastFailure);
        }

        /// <summary>
        /// The next move after a charged round: the note of a stuck streak, a climb when the rung's rounds are used up, the end of the
        /// conversation, and a new session after a stalled call.
        /// </summary>
        private async Task NextMoveAsync(RoundStart start, ModelAttemptResult model, JudgedRound judged)
        {
            // The same infrastructure outcome again and again gets a note in the next feedback; on the third the conversation ends and
            // the next round (a new attempt) starts fresh with the diagnosis first. The step is not parked here: the last attempt keeps
            // its conversation, and the ladder decides below, as always.
            bool endsConversation = judged.Stuck.Action == StuckAction.Stop && start.Attempt < PlanRunner.MaxAttemptsPerStep;
            _lastFailure = WithStuckNote(_lastFailure, judged.Stuck, endsConversation);

            // A worker that ran out of time on a round is not given the step's remaining time again when the hub may take it
            // over: the rescue starts at once (a worker-only plan keeps its worker, as before).
            bool hubRung = _runner.HubRungAvailable(_step, _hub, _hubAllowed, model.ModelNode);
            bool tooSlow = model.TimedOut && hubRung && _ladder.Rung == RepairLadder.RequestedTierRung;
            // A rewrite that changed nothing (an answer that held no whole file) does not end the stage: the next one is asked afresh.
            RepairDecision decision = RepairLadder.Decide(_ladder.Rung, _ladder.RoundsInRung, _runner.RoundsAllowed(start.Rewrite),
                new RoundNoChange(!start.Rewrite && (judged.Outcome.NoChange || tooSlow),
                    tooSlow && !judged.Outcome.NoChange ? "the worker ran out of time on this round" : NoChangeReason(judged.Outcome)), hubRung);
            // A rewrite rung that only offers files the step may not write cannot get better by being asked again: its rounds are not spent.
            if (start.Rewrite && decision.Move == RepairMove.NextRound &&
                RewriteFileRules.RefusedRounds(Store.StepEventsSinceRetry(_plan.Id, _step.Id)) >= RewriteFileRules.RefusedRoundsToGiveUp)
            {
                decision = new RepairDecision(RepairMove.GiveUp, _ladder.Rung,
                    $"{RewriteFileRules.RefusedRoundsToGiveUp} rewrite rounds in a row offered only files this step may not write");
            }

            // A rewrite rung whose replies keep giving the file back as it is changes nothing either: it is not asked a third time.
            if (start.Rewrite && decision.Move == RepairMove.NextRound &&
                RewriteFileRules.UnchangedRounds(Store.StepEventsSinceRetry(_plan.Id, _step.Id)) >= RewriteFileRules.UnchangedRoundsToGiveUp)
            {
                decision = new RepairDecision(RepairMove.GiveUp, _ladder.Rung,
                    $"{RewriteFileRules.UnchangedRoundsToGiveUp} rewrite rounds in a row gave the file back unchanged");
            }

            if (decision.Move != RepairMove.NextRound)
            {
                await MoveAsync(start, model, decision);
                if (_chat.Over)
                {
                    _chat.Session = null;
                }
            }

            if (endsConversation && !_chat.Over && !_gaveUp)
            {
                _chat.Over = true;
                _chat.Session = null;
            }

            // The call left behind by a stalled round may still be running in this conversation: the next round opens a new one.
            if (model.Stalled)
            {
                _chat.Session = OpenSessionFor(_step);
            }
        }
    }
}
