namespace AgentFleet;

/// <summary>
/// The result a round's check gives under the step's own rules: the tests step's decision (which freezes the tests it accepts),
/// a passing check that verified nothing it names, and a passing check whose tests do not test the change (fail-first).
/// </summary>
internal sealed class StepCheckVerdict(PlanRunnerOptions options, StepBaselines baselines, PlanWorkSnapshots snapshots,
    FrozenTestKeeper frozenTests, UnverifiedPass unverifiedPass)
{
    /// <summary>
    /// Decides the round's result from its check. Unverified is the reason a passing check could not show the work done (null when
    /// it could, or for the tests step); the tests the tests step accepts are added to frozenNow.
    /// </summary>
    public async Task<(StepCompletion Result, string? Unverified)> DecideAsync(RepairRound round, CheckedRound checkedRound, WorkChange change,
        List<string> frozenNow, CancellationToken cancellationToken)
    {
        PlanRecord plan = round.Site.Plan;
        PlanStep step = round.Site.Step;
        StepCompletion result = checkedRound.Result;
        if (options.IsTestFirstTestsStep(step))
        {
            WorkSnapshot? baseline = baselines.WorkSnapshotAt(plan, step);
            WorkChange total = await snapshots.ChangedFilesSinceAsync(plan, baseline, cancellationToken);
            bool known = baseline is not null && total.After is not null && baseline.Uncaptured.Count == 0 &&
                total.After.Uncaptured.Count == 0 && baseline.Head == total.After.Head;
            IReadOnlyList<string>? accepted = known ? total.Files : null;
            result = frozenTests.DecideTestsStep(round, result, accepted);
            if (result.Done && accepted is not null) frozenTests.FreezeAcceptedTests(plan, step, accepted, frozenNow);
        }

        // A check that passes although the step changed nothing it names cannot show that the step's work is done.
        string? unverifiedReason = !options.IsTestFirstTestsStep(step) && result.Done
            ? unverifiedPass.Reason(round.Site, change.Files, round.IsFinalValidation, result.Output ?? result.Message)
            : null;
        if (unverifiedReason is not null)
        {
            string unverified = UnverifiedPass.Message(step, unverifiedReason);
            result = new StepCompletion(false, unverified, unverified, result.Restored);
        }

        if (result.Done && unverifiedReason is null && options.FailFirst == FailFirstMode.Enforce && checkedRound.FailFirst?.Outcome == "passed-before")
        {
            const string feedback = "Your tests also pass on the code as it was before this step, so they do not test your change. Add tests for what this step must make true; they must fail without your change.";
            result = new StepCompletion(false, feedback, feedback, result.Restored);
        }

        return (result, unverifiedReason);
    }
}
