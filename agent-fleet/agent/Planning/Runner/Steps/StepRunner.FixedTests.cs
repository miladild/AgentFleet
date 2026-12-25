namespace AgentFleet;

/// <summary>
/// Fixed tests that stay red: a second model says whether a test or the code is wrong (see FixedTestsReview). When a test is wrong,
/// the step's work is taken back and the tests go to their writer once more; they are reviewed and fixed again like new ones.
/// </summary>
internal sealed partial class StepRunner
{
    private const string GoesOnWithoutAnswer = "The step goes on.";

    /// <summary>The second model's answer about the fixed tests; null when nobody could answer.</summary>
    private async Task<(ReviewVerdict Verdict, string Text)?> AskAboutFixedTestsAsync(LadderRound at, PlanFrozenTestSet set, string checkOutput,
        CancellationToken cancellationToken)
    {
        PlanStep step = at.Site.Step;
        PlanRecord latest = Store.Get(at.Site.Plan.Id) ?? at.Site.Plan;
        var notes = new ReviewNotes(Store, StepEventScope.For(new StepAttempt(latest, step, at.Site.Attempt, at.Site.Tier), null, null, at.Rung, at.Round),
            RunEventKind.FixedTestsReview);

        (string tier, string? reviewer, string? unavailable) = Reviewers.ChooseReviewer(latest, step, at.Site.Model, isTests: true);
        if (reviewer is null)
        {
            notes.Add($"The fixed tests stay red, and no second model can read them ({unavailable}). {GoesOnWithoutAnswer}", "Skipped");
            return null;
        }

        ReviewFile[] tests = [.. _collaborators.Verification.FrozenTests.ReadFrozenTestFiles(latest, set).Select(file => new ReviewFile(file.Path, file.Text))];
        List<ReviewFile> code = IndependentReviewers.ReadFilesToReview(latest, step, [], _collaborators.Records.Baselines.ContentAtStart(latest, step));
        int withoutFiles = FixedTestsReview.BuildPrompt(latest, step, new ReviewMaterial([], []), checkOutput).Length;
        ReviewMaterial material = ReviewMaterial.Fit([.. tests, .. code.Where(file => tests.All(test => test.Path != file.Path))],
            StepReview.FileBudget(Services.ContextWindowOf(reviewer, tier), withoutFiles));
        notes.LeftOut = material.LeftOut;
        var call = new ReviewerCall(latest, step, tier, reviewer, notes, FixedTestsReview.AskForTheList, GoesOnWithoutAnswer);
        if (await AskReviewerAsync(call, FixedTestsReview.BuildPrompt(latest, step, material, checkOutput), cancellationToken) is not { } reply)
        {
            return null;
        }

        ReviewVerdict verdict = StepReview.Parse(reply.Text);
        if (!verdict.IsUsable)
        {
            notes.Add($"{reviewer} did not say whether the fixed tests or the code is wrong. {GoesOnWithoutAnswer}", "NoVerdict", reviewer);
            return null;
        }

        notes.Add(verdict.Kind == ReviewKind.Fail
            ? $"The fixed tests stay red. {reviewer} read them against the code and finds the tests wrong. {RunText.Summarize(verdict.Text)}"
            : $"The fixed tests stay red. {reviewer} read them against the code and finds the tests right. {RunText.Summarize(reply.Text)}",
            verdict.Kind == ReviewKind.Fail ? "TestsWrong" : "TestsRight", reviewer);
        return (verdict, reply.Text);
    }

    /// <summary>
    /// Takes the step's work back and gives the tests to their writer again. False, with nothing changed in the plan, when that is not
    /// possible: it was done before, another step runs or was built on these tests, or the files cannot be put back.
    /// </summary>
    private async Task<bool> TryReopenTestsAsync(PlanRecord plan, PlanStep step, PlanFrozenTestSet set, string findings, CancellationToken cancellationToken)
    {
        PlanRecord latest = Store.Get(plan.Id) ?? plan;
        bool openedBefore = (latest.Events ?? []).Any(runEvent => runEvent.StepId == set.StepId && runEvent.FailureClass == FleetPlanStore.TestsReopenedClass);
        bool othersInvolved = latest.Steps.Any(other => other.Id != step.Id && (other.Status == StepStatus.Running || (other.IsDone && other.Id > set.StepId)));
        if (openedBefore || othersInvolved || _collaborators.Records.Baselines.WorkSnapshotAt(latest, step) is not { } start)
        {
            return false;
        }

        WorkRestore restored = await Snapshots.RestoreToSnapshotAsync(latest, start, cancellationToken);
        if (restored.Refusal is not null)
        {
            Logger.LogWarning("Plan {PlanId} step {StepId}: the fixed tests are wrong, but the step's work could not be taken back: {Reason}.",
                plan.Id, step.Id, restored.Refusal);
            return false;
        }

        _collaborators.Verification.FrozenTests.Reopen(plan.Id, set.StepId, step.Id, FixedTestsReview.ReopenedMessage(findings));
        _collaborators.Records.Baselines.Forget(plan.Id, set.StepId);
        _collaborators.Records.Baselines.Forget(plan.Id, step.Id);
        Logger.LogWarning("Plan {PlanId}: the fixed tests of step {TestsStepId} are wrong and go back to their writer.", plan.Id, set.StepId);
        return true;
    }
}
