namespace AgentFleet;

// The rest of a round that gave a verdict: a failed check, the charge to the rung, the ruling on a test, and the next move.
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
            StepCompletion result = judged.Result;
            CheckedRound checkedRound = judged.Check.Checked;
            _lastFailure = _runner.ComposeRoundFailure(_plan, _step, result, judged.Check.RestoredNow, checkedRound.Note, checkedRound.TypecheckNote);

            if (EnvironmentProblems.BlockReason(_lastFailure) is { } environmentReason)
            {
                if (EnvironmentProblems.IsToolchainIssue(environmentReason))
                {
                    (string? alternate, string detail) = await _runner._machines.SelectRetryMachineAsync(_plan, _step, start.Tier, _cancellationToken);
                    if (alternate is not null)
                    {
                        _routing.WorkspaceOverride = alternate;
                        (_plan, _step) = _runner.KeepReplacementMachine(_plan, _step, alternate);
                        _runner._store.AddEvent(_plan.Id, _step.Id, start.Attempt, RunEventKind.RecoveryRouted, start.Tier,
                            node: null,
                            detail: $"The worker check reported a missing or incompatible runtime. {detail}",
                            modelNode: null, workspaceNode: alternate, rung: _ladder.Rung, round: start.Round);

                        // The conversation so far was held on a machine whose toolchain cannot run the check: start
                        // a new one on the replacement, with what was tried. The round is in the log, so it counts.
                        _ladder.RoundsInRung++;
                        _ladder.RoundsTotal++;
                        _chat.Session = null;
                        _chat.Over = true;
                        return RoundResult.Continue;
                    }
                }

                _runner._parking.ParkForEnvironment(_plan, _step, start.Attempt, start.Tier, model.ModelNode, _lastFailure, environmentReason);
                return RoundResult.StepStopped;
            }

            StepEventScope checkAt = StepEventScope.For(_plan, _step, start.Attempt, start.Tier, model.ModelNode, model.Machine, _ladder.Rung, start.Round);
            _runner._store.AddEvent(checkAt.PlanId, checkAt.Event(
                _step.Id == _plan.Steps.Max(candidate => candidate.Id) ? RunEventKind.FinalValidationFailed : RunEventKind.CheckFailed,
                _lastFailure ?? string.Empty)
                with { OutcomeClass = CheckOutcomeName(result, checkedRound.TimedOut), Seconds = checkedRound.Seconds });
            _plan = _runner._store.Get(_plan.Id)!;

            (_best, _rollback, _lastFailure) = await _runner.KeepBestOrRollBackAsync(_plan, _step, start.Attempt, start.Tier, model, _ladder.Rung,
                start.Round, judged.CheckPassed, judged.Change, result, judged.Outcome, _best, _lastFailure, _cancellationToken);
            return null;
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
                _runner._logger.LogInformation(
                    "Plan {PlanId} step {StepId} round {Round} left {Failing} failing, fewer than before: it does not use up the rung's rounds.",
                    _plan.Id, _step.Id, start.Round, failingNow);
            }
            else if (!judged.ExtraRound)
            {
                // A round whose check hit the time limit, a crash or an open handle says little about the work: a few per attempt
                // are not charged to the rung, so the ladder does not climb for what the environment did.
                if (judged.StuckInfra && _chat.UnchargedRounds < _runner._options.Harness.StuckUnchargedRoundsPerAttempt)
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
            (TestRulingOutcome ruling, _plan) = await _runner._testRulings.ArbitrateRoundAsync(_rulings, _plan, _step, start.Attempt, start.Tier, model,
                judged.Change.Files, judged.Result, _ladder.Rung, start.Round, _cancellationToken);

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
                !start.Rewrite && (judged.Outcome.NoChange || tooSlow),
                tooSlow && !judged.Outcome.NoChange ? "the worker ran out of time on this round" : NoChangeReason(judged.Outcome), hubRung);
            if (decision.Move != RepairMove.NextRound)
            {
                (_ladder.Rung, _ladder.RoundsInRung, _routing.ModelOverride, _chat.Over, _gaveUp, _handover) = await _runner.MoveAsync(
                    _plan, _step, decision, _ladder.Rung, start.Attempt, start.Tier, model, _routing.ModelOverride, _routing.WorkspaceOverride, _hub,
                    _hubAllowed, _cancellationToken);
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
