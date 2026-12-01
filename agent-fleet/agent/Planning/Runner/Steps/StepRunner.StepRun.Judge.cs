namespace AgentFleet;

// The check of a round that gave a verdict, and the judgement of what the check said.
internal sealed partial class StepRunner
{
    private sealed partial class StepRun
    {
        /// <summary>What the check gave: the checked round, whether it is the final validation, and the tests it put back before it ran.</summary>
        private sealed record RoundCheck(CheckedRound Checked, bool IsFinal, List<string> RestoredNow);

        /// <summary>A round after its judgement: what the check said, what the round changed and what the stuck guard saw.</summary>
        private sealed record JudgedRound(RoundCheck Check, StepCompletion Result, WorkChange Change, bool CheckPassed, bool ExtraRound,
            RoundOutcome Outcome, StuckDecision Stuck, bool StuckInfra, long? Verification);

        /// <summary>Runs the approved check on what the round did. A failed check is judged by the caller, a park is handled there too.</summary>
        private async Task<RoundCheck> RunCheckAsync(RoundStart start, ModelAttemptResult model)
        {
            _routing.FailedModels.Clear();
            _routing.FailedWorkspaces.Clear();
            List<string> restoredNow = [];
            bool isFinalValidation = !_runner._options.IsTestFirstTestsStep(_step) && _step.Id == _plan.Steps.Max(candidate => candidate.Id);
            CheckedRound checkedRound = await _runner._checks.CheckRoundAsync(_plan, _step, start.Attempt, start.Tier, model, _ladder.Rung, start.Round,
                isFinalValidation, restoredNow, _cancellationToken);
            (_plan, _step) = (checkedRound.Plan, checkedRound.Step);
            return new RoundCheck(checkedRound, isFinalValidation, restoredNow);
        }

        /// <summary>
        /// Judges a round whose check ran: the tests step's decision, the acceptance rules, the review, the records of the check and
        /// of the round, and the stuck guard. The round's result may change on the way.
        /// </summary>
        private async Task<JudgedRound> JudgeRoundAsync(RoundStart start, ModelAttemptResult model, RoundCheck check)
        {
            WorkChange change = await _runner._tools.ChangedFilesSinceAsync(_plan, model.WorkBefore, _cancellationToken);
            List<string> frozenNow = [];
            StepCompletion result = await DecideCheckResultAsync(start, model, check, change, frozenNow);
            bool checkPassed = result.Done;
            (result, bool chargedSendBack) = await _runner._acceptance.ApplyAcceptanceRulesAsync(_plan, _step, start.Attempt, start.Tier, model, _ladder.Rung,
                start.Round, check.IsFinal, change.Files, check.Checked.FinalCheck, result, _cancellationToken);

            bool extraRound = checkPassed && !result.Done && !chargedSendBack;

            // A check that passes is not yet a step that is done: a model that did not write the code reads it against the step.
            string? findings = !_runner._options.IsTestFirstTestsStep(_step) && result.Done
                ? await _runner.ReviewAcceptedStepAsync(_plan, _step, start.Attempt, start.Tier, model, change.Files, _ladder.Rung, start.Round,
                    _cancellationToken)
                : null;
            _lastReviewFailed = findings is not null;
            if (findings is not null)
            {
                string rejected = StepReview.RejectionMessage(findings);
                result = new StepCompletion(false, rejected, rejected, result.Restored);
            }

            _runner._frozenTests.RecordFrozenTests(_plan, _step, start.Attempt, start.Tier, model, _ladder.Rung, start.Round, frozenNow, check.RestoredNow);
            long? verification = _runner._contexts.CheckResult(_plan, _step, start.Attempt, result, model.ModelNode);
            TimeSpan roundTime = _runner._clock.UtcNow() - start.StartedAt;
            _worked += roundTime;
            RoundOutcome outcome = await _runner._rounds.RecordClassifiedAsync(_plan, _step, start.Attempt, model,
                result.Output ?? result.Message, result.Done, change.Files, _ladder.Rung, start.Round, (int)Math.Ceiling(roundTime.TotalSeconds));

            (StuckDecision stuck, bool stuckInfra) = ObserveCheckStuck(start, model, check, result);
            return new JudgedRound(check, result, change, checkPassed, extraRound, outcome, stuck, stuckInfra, verification);
        }

        /// <summary>
        /// The result the check gives under the step's own rules: the tests step's decision (which freezes the tests it accepts), a
        /// passing check that verified nothing it names, and a passing check whose tests do not test the change (fail-first).
        /// </summary>
        private async Task<StepCompletion> DecideCheckResultAsync(RoundStart start, ModelAttemptResult model, RoundCheck check, WorkChange change,
            List<string> frozenNow)
        {
            CheckedRound checkedRound = check.Checked;
            StepCompletion result = checkedRound.Result;
            if (_runner._options.IsTestFirstTestsStep(_step))
            {
                PlanTools.WorkSnapshot? baseline = _runner._baselines.WorkSnapshotAt(_plan, _step);
                WorkChange total = await _runner._tools.ChangedFilesSinceAsync(_plan, baseline, _cancellationToken);
                bool known = baseline is not null && total.After is not null && baseline.Uncaptured.Count == 0 &&
                    total.After.Uncaptured.Count == 0 && baseline.Head == total.After.Head;
                IReadOnlyList<string>? accepted = known ? total.Files : null;
                result = _runner._frozenTests.DecideTestsStep(_plan, _step, start.Attempt, start.Tier, _ladder.Rung, start.Round, model, result, accepted);
                if (result.Done && accepted is not null) _runner._frozenTests.FreezeAcceptedTests(_plan, _step, accepted, frozenNow);
            }

            // A check that passes although the step changed nothing it names cannot show that the step's work is done.
            _lastUnverified = !_runner._options.IsTestFirstTestsStep(_step) && result.Done
                ? _runner._unverified.Reason(_plan, _step, model, change.Files, check.IsFinal, result.Output ?? result.Message)
                : null;
            if (_lastUnverified is not null)
            {
                string unverified = UnverifiedPass.Message(_step, _lastUnverified);
                result = new StepCompletion(false, unverified, unverified, result.Restored);
            }

            if (result.Done && _lastUnverified is null && _runner._options.FailFirst == FailFirstMode.Enforce && checkedRound.FailFirst?.Outcome == "passed-before")
            {
                const string feedback = "Your tests also pass on the code as it was before this step, so they do not test your change. Add tests for what this step must make true; they must fail without your change.";
                result = new StepCompletion(false, feedback, feedback, result.Restored);
            }

            return result;
        }

        // The kind of result the check gave, counted against the attempt's streak of the same infrastructure outcome.
        private (StuckDecision Stuck, bool Infra) ObserveCheckStuck(RoundStart start, ModelAttemptResult model, RoundCheck check, StepCompletion result)
        {
            StuckDecision stuck = default;
            bool stuckInfra = false;
            if (_runner._options.Harness.StuckGuardEnabled)
            {
                StepCompletion given = check.Checked.CheckResult ?? result;
                OutcomeClass checkClass = CheckOutcomeClass(given, check.Checked.TimedOut, textMayTellTimeLimit: true);
                stuckInfra = OutcomeClassifier.IsInfra(checkClass);
                stuck = _runner._stuckLog.Observe(_plan.Id, _step.Id, start.Attempt, start.Tier, model.Machine, model.ModelNode, _ladder.Rung, start.Round,
                    OutcomeClassifier.TestRunFamily, checkClass, given.Output ?? given.Message, "the check");
            }

            return (stuck, stuckInfra);
        }
    }
}
