namespace AgentFleet;

// A step's test rulings: when one is asked for and how long its note stays.
internal sealed partial class PlanRunner
{
    /// <summary>What a step keeps about test rulings between its rounds.</summary>
    private sealed class StepRulings(CarriedRuling? carried)
    {
        // A ruling is given once per step, so its note leads every later failure of the step, not only the next one: measured, a
        // ruler named the exact fix, the next answer made no tool call, and the seven rounds after it never saw the ruling again.
        // A code-wrong ruling from before the runner's own retry of this step is kept (see CarriedRulingOf), for as long as the check
        // fails with the error it was made for (see RulingFailure).
        public string? Note { get; set; } = carried?.Note;

        public string? FailureLine { get; set; } = carried?.FailureLine;

        // Rounds in a row whose check failed only on tests the step wrote itself (see RuleOnOwnTestAsync).
        public int OwnTestRounds { get; set; }

        /// <summary>The failure with the ruling in front of it.</summary>
        public string Lead(string? failure) => $"{Note}\n\n{failure}";
    }

    /// <summary>
    /// Has an independent model rule on a test, when the round calls for it: a frozen test the step disputed, or the
    /// step's own tests after rounds failing only on them. Then keeps or drops the note that leads later failures.
    /// </summary>
    private async Task<(TestRulingOutcome Ruling, PlanRecord Plan)> ArbitrateRoundAsync(StepRulings rulings, PlanRecord plan,
        PlanStep step, int attempt, string tier, ModelAttemptResult model, IReadOnlyList<string> changedFiles, StepCompletion result,
        int rung, int round, CancellationToken cancellationToken)
    {
        // An independent model rules on a frozen test the step disputed. A corrected test gives the rung its rounds back.
        TestRulingOutcome ruling = NoRuling;
        if (_options.TestFirst == TestFirstMode.On && model.Dispute is not null)
        {
            ruling = await RuleOnDisputeAsync(plan, step, attempt, tier, model, changedFiles, result.Output ?? result.Message,
                rung, round, cancellationToken);
            plan = _store.Get(plan.Id) ?? plan;
        }

        // A test the step wrote itself may be the wrong side: after rounds in a row failing only on such tests, an
        // independent model rules on it. A step that only writes tests is left alone: its tests fail until the code exists.
        if (_options.Harness.EnableArbiter && ruling.Note is null && step.Kind != "tests")
        {
            string checkText = result.Output ?? result.Message;
            IReadOnlyList<TestFileText> ownTests = ReadOwnTestFiles(plan, step);
            rulings.OwnTestRounds = OnlyOwnTestsFail(checkText, ownTests) ? rulings.OwnTestRounds + 1 : 0;
            if (rulings.OwnTestRounds >= _options.Harness.ArbiterAfterRounds)
            {
                ruling = await RuleOnOwnTestAsync(plan, step, attempt, tier, model, changedFiles, checkText, ownTests, rulings.OwnTestRounds,
                    rung, round, cancellationToken);
                plan = _store.Get(plan.Id) ?? plan;
                rulings.OwnTestRounds = 0;
            }
        }

        string checkTextNow = result.Output ?? result.Message;
        if (ruling.Note is not null)
        {
            rulings.Note = ruling.Note;
            rulings.FailureLine = RulingFailure.Line(checkTextNow);
        }
        else if (rulings.Note is not null && !RulingFailure.StillApplies(rulings.FailureLine, checkTextNow))
        {
            // The failure the ruling was made for is gone and the check fails with another error: the note would send the
            // worker after something that is no longer there (measured, 13 rounds). The ruling is not given again.
            RecordRulingDropped(plan, step, attempt, tier, model, rung, round, rulings.FailureLine, RulingFailure.Line(checkTextNow));
            rulings.Note = null;
            rulings.FailureLine = null;
        }

        return (ruling, plan);
    }
}
