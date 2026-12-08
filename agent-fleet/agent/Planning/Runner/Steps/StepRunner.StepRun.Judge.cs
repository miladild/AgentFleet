namespace AgentFleet;

/// <summary>
/// The check of a round that gave a verdict, and the judgement of what the check said about the step.
/// </summary>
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
            bool isFinalValidation = !Options.IsTestFirstTestsStep(_step) && _step.Id == _plan.Steps.Max(candidate => candidate.Id);
            var round = new RepairRound(new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model), _ladder.Rung, start.Round, isFinalValidation);
            CheckedRound checkedRound = await Checks.CheckRoundAsync(round, restoredNow, _cancellationToken);
            (_plan, _step) = (checkedRound.Plan, checkedRound.Step);
            return new RoundCheck(checkedRound, isFinalValidation, restoredNow);
        }

        /// <summary>
        /// Judges a round whose check ran: the tests step's decision, the acceptance rules, the review, the records of the check and
        /// of the round, and the stuck guard. The round's result may change on the way.
        /// </summary>
        private async Task<JudgedRound> JudgeRoundAsync(RoundStart start, ModelAttemptResult model, RoundCheck check)
        {
            WorkChange change = await Tools.Snapshots.ChangedFilesSinceAsync(_plan, model.WorkBefore, _cancellationToken);
            List<string> frozenNow = [];
            StepCompletion result = await DecideCheckResultAsync(start, model, check, change, frozenNow);
            bool checkPassed = result.Done;
            var round = new RepairRound(new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model), _ladder.Rung, start.Round, check.IsFinal);
            (result, bool chargedSendBack) = await Acceptance.ApplyAcceptanceRulesAsync(round, change.Files, check.Checked.FinalCheck, result,
                _cancellationToken);

            bool extraRound = checkPassed && !result.Done && !chargedSendBack;

            // A check that passes is not yet a step that is done: a model that did not write the code reads it against the step.
            string? findings = !Options.IsTestFirstTestsStep(_step) && result.Done
                ? await _runner.ReviewAcceptedStepAsync(At(start, model), change.Files, _cancellationToken)
                : null;
            _lastReviewFailed = findings is not null;
            if (findings is not null)
            {
                string rejected = StepReview.RejectionMessage(findings);
                result = new StepCompletion(false, rejected, rejected, result.Restored);
            }

            FrozenTests.RecordFrozenTests(new RepairRound(new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model), _ladder.Rung, start.Round,
                check.IsFinal), frozenNow, check.RestoredNow);
            long? verification = Contexts.CheckResult(_plan, _step, start.Attempt, result, model.ModelNode);
            TimeSpan roundTime = Clock.UtcNow() - start.StartedAt;
            _worked += roundTime;
            RoundOutcome outcome = await Rounds.RecordClassifiedAsync(_plan, _step, start.Attempt, model,
                new RoundReport(result.Output ?? result.Message, result.Done, change.Files,
                    new RoundPosition(_ladder.Rung, start.Round, (int)Math.Ceiling(roundTime.TotalSeconds))));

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
            if (Options.IsTestFirstTestsStep(_step))
            {
                WorkSnapshot? baseline = Baselines.WorkSnapshotAt(_plan, _step);
                WorkChange total = await Tools.Snapshots.ChangedFilesSinceAsync(_plan, baseline, _cancellationToken);
                bool known = baseline is not null && total.After is not null && baseline.Uncaptured.Count == 0 &&
                    total.After.Uncaptured.Count == 0 && baseline.Head == total.After.Head;
                IReadOnlyList<string>? accepted = known ? total.Files : null;
                result = FrozenTests.DecideTestsStep(new RepairRound(new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model), _ladder.Rung,
                    start.Round, check.IsFinal), result, accepted);
                if (result.Done && accepted is not null) FrozenTests.FreezeAcceptedTests(_plan, _step, accepted, frozenNow);
            }

            // A check that passes although the step changed nothing it names cannot show that the step's work is done.
            _lastUnverified = !Options.IsTestFirstTestsStep(_step) && result.Done
                ? Unverified.Reason(new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model), change.Files, check.IsFinal,
                    result.Output ?? result.Message)
                : null;
            if (_lastUnverified is not null)
            {
                string unverified = UnverifiedPass.Message(_step, _lastUnverified);
                result = new StepCompletion(false, unverified, unverified, result.Restored);
            }

            if (result.Done && _lastUnverified is null && Options.FailFirst == FailFirstMode.Enforce && checkedRound.FailFirst?.Outcome == "passed-before")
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
            if (Harness.StuckGuardEnabled)
            {
                StepCompletion given = check.Checked.CheckResult ?? result;
                OutcomeClass checkClass = CheckOutcomeClass(given, check.Checked.TimedOut, textMayTellTimeLimit: true);
                stuckInfra = OutcomeClassifier.IsInfra(checkClass);
                stuck = StuckLog.Observe(StepEventScope.For(new StepAttempt(_plan, _step, start.Attempt, start.Tier), model.ModelNode, model.Machine, _ladder.Rung, start.Round),
                    OutcomeClassifier.TestRunFamily, checkClass, given.Output ?? given.Message, "the check");
            }

            return (stuck, stuckInfra);
        }

        // Marks the step done and writes down the check that passed.
        private void RecordPassedStep(RoundStart start, ModelAttemptResult model, JudgedRound judged)
        {
            StepCompletion result = judged.Result;
            Tools.Completion.CommitStepDone(_plan.Id, _step.Id, RunText.Summarize(model.Summary));
            // Only an accepted step's whole-project check becomes a baseline for the steps that depend on it.
            Acceptance.CommitFinalCheckOutcome(_plan.Id, _step.Id);
            StepEventScope passedAt = new StepAttemptSite(_plan, _step, start.Attempt, start.Tier, model).ScopeAt(_ladder.Rung, start.Round);
            Store.AddEvent(passedAt.PlanId, passedAt.Event(RunEventKind.CheckPassed,
                    Options.IsTestFirstTestsStep(_step) ? $"`{_step.Verify}` failed on the new tests as required." : judged.Check.IsFinal ? $"Final validation passed: `{_step.Verify}`." : $"`{_step.Verify}` passed.")
                with { OutcomeClass = CheckOutcomeName(result, judged.Check.Checked.TimedOut), Seconds = judged.Check.Checked.Seconds });
            if (judged.Check.IsFinal)
            {
                Store.AddEvent(passedAt.PlanId, passedAt.Event(RunEventKind.FinalValidationPassed, $"`{_step.Verify}` passed on the final synced checkout."));
            }
            Store.AddEvent(_plan.Id,
                RunEvents.ForStep(_step.Id, start.Attempt, start.Tier, RunEventKind.StepDone, StartingState.StepDoneDetail(_plan, _step, start.Attempt, result.Restored)));
            Contexts.StepDone(_plan, _step, judged.Verification, model.ModelNode ?? model.Machine);
            // After the step-done note: the note reads the stray files from the starting state.
            Baselines.Forget(_plan.Id, _step.Id);
        }
    }
}
