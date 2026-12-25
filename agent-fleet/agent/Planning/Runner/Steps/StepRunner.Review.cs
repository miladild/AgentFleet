namespace AgentFleet;

/// <summary>
/// The second opinion: before a step whose check passed is accepted, a model that did not write its code reads the changed
/// files against the step's text (see StepReview). Where the reviewer finds the requirements unmet, the round counts as
/// failed and the findings go back to the step's model like a failing check; the repair ladder bounds it. New tests are read the
/// same way before they are fixed (see TestsReview), and are sent back twice at most: the reviewer may be the one who is wrong. A reviewer that
/// cannot be reached, gives no verdict, or does not exist never blocks a step.
/// </summary>
internal sealed partial class StepRunner
{
    private static readonly TimeSpan ReviewTimeLimit = TimeSpan.FromMinutes(8);

    // How often a reviewer may send new tests back.
    private const int MostTestsSentBack = 2;

    /// <returns>The reviewer's findings when it rejected the step; null when the step may be accepted.</returns>
    private async Task<string?> ReviewAcceptedStepAsync(LadderRound at, IReadOnlyList<string> changedFiles, CancellationToken cancellationToken)
    {
        PlanStep step = at.Site.Step;
        PlanRecord latest = Store.Get(at.Site.Plan.Id) ?? at.Site.Plan;
        if (!PlanSecondOpinion.IsOn(latest, step) || step.Files.Count == 0)
        {
            return null;
        }

        var notes = new ReviewNotes(Store, StepEventScope.For(new StepAttempt(at.Site.Plan, step, at.Site.Attempt, at.Site.Tier), null, null, at.Rung, at.Round));
        bool isTests = _collaborators.Core.Options.IsTestFirstTestsStep(step);
        List<ReviewFile> files = IndependentReviewers.ReadFilesToReview(latest, step, changedFiles, _collaborators.Records.Baselines.ContentAtStart(latest, step), isTests);
        if (files.Count == 0)
        {
            notes.Add("Nothing the step changed could be read, so there was nothing to review.", "Skipped");
            return null;
        }

        if (isTests && AcceptedWithoutLastReview(latest.Id, step.Id))
        {
            notes.Add("The tests were sent back twice after a review, so they are accepted on their check.", "Skipped");
            return null;
        }

        (string reviewerTier, string? reviewer, string? unavailable) = Reviewers.ChooseReviewer(latest, step, at.Site.Model, isTests);
        notes.HubReason = HubDeclineReason(latest, step, at.Site.Model, reviewer);
        if (reviewer is null)
        {
            notes.Add($"No independent reviewer is available ({unavailable}); the step is accepted on its check.", "Skipped");
            return null;
        }

        int budget = StepReview.FileBudget(Services.ContextWindowOf(reviewer, reviewerTier), ReviewPrompt(latest, step, new ReviewMaterial([], []), isTests).Length);
        ReviewMaterial material = ReviewMaterial.Fit(files, budget);
        if (material.Shown.Count == 0)
        {
            notes.Add($"The step's files do not fit in the context window of the reviewer ({reviewer}); the step is accepted on its check.", "Skipped", reviewer);
            return null;
        }

        notes.LeftOut = material.LeftOut;
        var call = new ReviewerCall(latest, step, reviewerTier, reviewer, notes,
            isTests ? TestsReview.AskForTheList : StepReview.AskForTheList, "The step is accepted on its check.");
        StepAgentReply? reply = await AskReviewerAsync(call, ReviewPrompt(latest, step, material, isTests), cancellationToken);
        return reply is null ? null : VerdictFindings(call, reply, isTests);
    }

    private static string ReviewPrompt(PlanRecord plan, PlanStep step, ReviewMaterial material, bool isTests) =>
        isTests ? TestsReview.BuildPrompt(plan, step, material) : StepReview.BuildPrompt(plan, step, material);

    // Tests that were sent back as often as allowed: nobody has read their last version.
    private bool AcceptedWithoutLastReview(string planId, int stepId) =>
        _collaborators.Core.Store.StepEventsSinceRetry(planId, stepId).Count(IsFailedReview) >= MostTestsSentBack;

    private static bool IsFailedReview(PlanRunEvent runEvent) => runEvent is { Kind: RunEventKind.StepReview, FailureClass: "Failed" };

    // The reason the hub declines to review a step whose author was another machine, when the step may be rescued on the hub; null otherwise.
    private string? HubDeclineReason(PlanRecord latest, PlanStep step, ModelAttemptResult model, string? reviewer)
    {
        string? hub = Services.Fleet?.Nodes.SingleOrDefault(node => !node.Vision && node.Fallback)?.Name;
        string? author = model.ModelNode ?? model.Machine;
        bool declined = hub is not null && !string.Equals(author, hub, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(reviewer, hub, StringComparison.OrdinalIgnoreCase);
        return declined && PlanRecoveryScope.AllowsHubRescue(latest, step) ? Services.HubModeDeclineReason(latest, step) : null;
    }

    // The reviewer's reply, or null when it could not answer in time or at all. The failure is logged and noted, and the step is accepted on its check.
    // A reply the runner cannot act on is asked for once more, in the same conversation.
    private async Task<StepAgentReply?> AskReviewerAsync(ReviewerCall call, string prompt, CancellationToken cancellationToken)
    {
        IStepSession session = Agent.OpenSession(PlanRunnerToolPolicy.StepReviewRole);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(ReviewTimeLimit);
            using IDisposable? folder = HubProjectFolderScope.For(call.Plan.WorkingDirectory);
            StepAgentReply reply = await session.SendAsync(prompt, call.Tier, call.Reviewer, limit.Token);
            if (!StepReview.Parse(reply.Text).IsUsable)
            {
                reply = await session.SendAsync(call.AskAgain, call.Tier, call.Reviewer, limit.Token);
            }

            // The run log holds a summary only. When a wrong step was accepted, the whole answer shows what the reviewer based its verdict on.
            Logger.LogInformation("Plan {PlanId} step {StepId}: the reviewer ({Reviewer}) answered:\n{Answer}", call.Plan.Id, call.Step.Id, call.Reviewer, reply.Text);
            return reply;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            string detail = exception is OperationCanceledException
                ? $"The reviewer ({call.Reviewer}) did not answer within {MachineAssignment.Duration(ReviewTimeLimit)}. {call.WithoutAnswer}"
                : $"The reviewer ({call.Reviewer}) could not be reached: {exception.Message} {call.WithoutAnswer}";
            Logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the step review failed.", call.Plan.Id, call.Step.Id);
            call.Notes.Add(detail, "Unavailable", call.Reviewer);
            return null;
        }
    }

    // Notes the reviewer's verdict in the run log, and returns the findings that go back to the step when the reviewer rejected it.
    private static string? VerdictFindings(ReviewerCall call, StepAgentReply reply, bool isTests)
    {
        ReviewVerdict verdict = StepReview.Parse(reply.Text);
        switch (verdict.Kind)
        {
            case ReviewKind.Pass:
                call.Notes.Add($"Reviewed by {call.Reviewer}, which did not write the code: passed. {RunText.Summarize(verdict.Text)}".TrimEnd(), "Passed", call.Reviewer);
                return null;
            case ReviewKind.Fail when verdict.IsUsable:
                call.Notes.Add($"Reviewed by {call.Reviewer}, which did not write the code: {(isTests ? "the tests have to be corrected" : "the step's requirements are not met")}. {RunText.Summarize(verdict.Text)}", "Failed", call.Reviewer);
                return verdict.Text;
            default:
                call.Notes.Add($"The reviewer ({call.Reviewer}) gave no verdict that says what is missing: {RunText.Summarize(reply.Text)} The step is accepted on its check.", "NoVerdict", call.Reviewer);
                return null;
        }
    }

    // The run-log notes of one second opinion. Once the hub has given a reason for not reviewing, every later note carries that reason; the
    // same goes for the files the reviewer was only told the names of.
    private sealed class ReviewNotes(IPlanRunLog store, StepEventScope scope, string kind = RunEventKind.StepReview)
    {
        public string? HubReason { get; set; }

        public IReadOnlyList<string> LeftOut { get; set; } = [];

        public void Add(string detail, string failureClass, string? node = null)
        {
            if (LeftOut.Count > 0)
            {
                detail = $"{detail} Not shown to the reviewer, for lack of room: {string.Join(", ", LeftOut)}.";
            }

            if (HubReason is not null)
            {
                detail = $"{detail} {HubReason}";
            }

            store.AddEvent(scope.PlanId, scope.Event(kind, detail) with { Node = node, FailureClass = failureClass });
        }
    }

    // What one call to the reviewer needs: the plan as it is now, the step, the reviewer's tier and name, the notes of this review, what is asked when the answer cannot be used, and what happens without an answer.
    private sealed record ReviewerCall(PlanRecord Plan, PlanStep Step, string Tier, string Reviewer, ReviewNotes Notes, string AskAgain, string WithoutAnswer);
}
