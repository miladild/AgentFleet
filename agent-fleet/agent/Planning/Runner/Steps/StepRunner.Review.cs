namespace AgentFleet;

/// <summary>
/// The second opinion: before a step whose check passed is accepted, a model that did not write its code reads the changed
/// files against the step's text (see StepReview). Where the reviewer finds the requirements unmet, the round counts as
/// failed and the findings go back to the step's model like a failing check; the repair ladder bounds it. A reviewer that
/// cannot be reached, gives no verdict, or does not exist never blocks a step.
/// </summary>
internal sealed partial class StepRunner
{
    private static readonly TimeSpan ReviewTimeLimit = TimeSpan.FromMinutes(8);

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
        List<(string Path, string Content)> files = IndependentReviewers.ReadFilesToReview(latest, step, changedFiles);
        if (files.Count == 0)
        {
            notes.Add("Nothing the step changed could be read, so there was nothing to review.", "Skipped");
            return null;
        }

        notes.HubReason = HubDeclineReason(latest, step, at.Site.Model);
        (string reviewerTier, string? reviewer, string? unavailable) = Reviewers.ChooseReviewer(latest, step, at.Site.Model);
        if (reviewer is null)
        {
            notes.Add($"No independent reviewer is available ({unavailable}); the step is accepted on its check.", "Skipped");
            return null;
        }

        var call = new ReviewerCall(latest, step, reviewerTier, reviewer, notes);
        StepAgentReply? reply = await AskReviewerAsync(call, StepReview.BuildPrompt(latest, step, files), cancellationToken);
        return reply is null ? null : VerdictFindings(call, reply);
    }

    // The reason the hub declines to review a step whose author was another machine, when the step may be rescued on the hub; null otherwise.
    private string? HubDeclineReason(PlanRecord latest, PlanStep step, ModelAttemptResult model)
    {
        string? hub = Services.Fleet?.Nodes.SingleOrDefault(node => !node.Vision && node.Fallback)?.Name;
        string? author = model.ModelNode ?? model.Machine;
        bool authoredElsewhere = hub is not null && !string.Equals(author, hub, StringComparison.OrdinalIgnoreCase);
        return authoredElsewhere && PlanRecoveryScope.AllowsHubRescue(latest, step) ? Services.HubModeDeclineReason(latest, step) : null;
    }

    // The reviewer's reply, or null when it could not answer in time or at all. The failure is logged and noted, and the step is accepted on its check.
    private async Task<StepAgentReply?> AskReviewerAsync(ReviewerCall call, string prompt, CancellationToken cancellationToken)
    {
        IStepSession session = Agent.OpenSession(PlanRunnerToolPolicy.StepReviewRole);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(ReviewTimeLimit);
            using IDisposable? folder = HubProjectFolderScope.For(call.Plan.WorkingDirectory);
            return await session.SendAsync(prompt, call.Tier, call.Reviewer, limit.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            string detail = exception is OperationCanceledException
                ? $"The reviewer ({call.Reviewer}) did not answer within {MachineAssignment.Duration(ReviewTimeLimit)}; the step is accepted on its check."
                : $"The reviewer ({call.Reviewer}) could not be reached: {exception.Message} The step is accepted on its check.";
            Logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the step review failed.", call.Plan.Id, call.Step.Id);
            call.Notes.Add(detail, "Unavailable", call.Reviewer);
            return null;
        }
    }

    // Notes the reviewer's verdict in the run log, and returns the findings that go back to the step when the reviewer rejected it.
    private static string? VerdictFindings(ReviewerCall call, StepAgentReply reply)
    {
        ReviewVerdict verdict = StepReview.Parse(reply.Text);
        switch (verdict.Kind)
        {
            case ReviewKind.Pass:
                call.Notes.Add($"Reviewed by {call.Reviewer}, which did not write the code: passed. {RunText.Summarize(verdict.Text)}".TrimEnd(), "Passed", call.Reviewer);
                return null;
            case ReviewKind.Fail:
                call.Notes.Add($"Reviewed by {call.Reviewer}, which did not write the code: the step's requirements are not met. {RunText.Summarize(verdict.Text)}", "Failed", call.Reviewer);
                return verdict.Text.Length > 0 ? verdict.Text : "The reviewer did not say what is missing; read the step's text again and check each requirement against the code and the tests.";
            default:
                call.Notes.Add($"The reviewer ({call.Reviewer}) gave no PASS or FAIL: {RunText.Summarize(reply.Text)} The step is accepted on its check.", "NoVerdict", call.Reviewer);
                return null;
        }
    }

    // The run-log notes of one second opinion. Once the hub has given a reason for not reviewing, every later note carries that reason.
    private sealed class ReviewNotes(FleetPlanStore store, StepEventScope scope)
    {
        public string? HubReason { get; set; }

        public void Add(string detail, string failureClass, string? node = null)
        {
            if (HubReason is not null)
            {
                detail = $"{detail} {HubReason}";
            }

            store.AddEvent(scope.PlanId, scope.Event(RunEventKind.StepReview, detail) with { Node = node, FailureClass = failureClass });
        }
    }

    // What one call to the reviewer needs: the plan as it is now, the step, the reviewer's tier and name, and the notes of this review.
    private sealed record ReviewerCall(PlanRecord Plan, PlanStep Step, string Tier, string Reviewer, ReviewNotes Notes);
}
