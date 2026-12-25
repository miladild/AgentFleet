namespace AgentFleet;

/// <summary>When the step's failure is only the fixed tests of an earlier step: who is wrong, and what happens then.</summary>
internal sealed partial class StepRunner
{
    private sealed partial class StepRun
    {
        // A second model is asked once in a pass of the step.
        private bool _fixedTestsRead;

        /// <summary>
        /// Asks a second model about fixed tests that failed in the same way twice, that the step's model disputed, or whose last version
        /// nobody has read. True when the tests were opened again: this step then waits for them.
        /// </summary>
        private async Task<bool> SendWrongTestsBackAsync(RoundStart start, ModelAttemptResult model, JudgedRound judged)
        {
            if (_fixedTestsRead || _deferPlanBlock || Options.TestFirst != TestFirstMode.On || Options.IsTestFirstTestsStep(_step) ||
                !PlanSecondOpinion.IsOn(_plan, _step) || FrozenTests.SetThatFails(_plan, _lastCheckOutput) is not { } set)
            {
                return false;
            }

            if (!judged.Outcome.SameAsPrevious && model.Dispute is null && !_runner.AcceptedWithoutLastReview(_plan.Id, set.StepId))
            {
                return false;
            }

            _fixedTestsRead = true;
            if (await _runner.AskAboutFixedTestsAsync(At(start, model), set, _lastCheckOutput!, _cancellationToken) is not { } answer)
            {
                return false;
            }

            if (answer.Verdict.Kind == ReviewKind.Pass)
            {
                _lastFailure = $"{FixedTestsReview.TestsAreRightNote(answer.Text)}\n\n{_lastFailure}";
                return false;
            }

            if (await _runner.TryReopenTestsAsync(_plan, _step, set, answer.Verdict.Text, _cancellationToken))
            {
                return true;
            }

            // The tests stay as they are, so the step will most likely be parked: the dispute makes the park name the test.
            FrozenTests.RecordDispute(StepEventScope.For(new StepAttempt(_plan, _step, start.Attempt, start.Tier), model.ModelNode, model.Machine, _ladder.Rung, start.Round),
                new TestDisputeCall("see the reason", $"A second model finds the fixed tests wrong: {answer.Verdict.Text}"));
            return false;
        }
    }
}
