namespace AgentFleet;

/// <summary>
/// The second opinion: before a step whose check passed is accepted, a model that did not write its code reads the changed
/// files against the step's text (see StepReview). Where the reviewer finds the requirements unmet, the round counts as
/// failed and the findings go back to the step's model like a failing check; the repair ladder bounds it. A reviewer that
/// cannot be reached, gives no verdict, or does not exist never blocks a step.
/// </summary>
internal sealed partial class PlanRunner
{
    private static readonly TimeSpan ReviewTimeLimit = TimeSpan.FromMinutes(8);

    /// <returns>The reviewer's findings when it rejected the step; null when the step may be accepted.</returns>
    private async Task<string?> ReviewAcceptedStepAsync(
        PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model, IReadOnlyList<string> changedFiles,
        int rung, int round, CancellationToken cancellationToken)
    {
        PlanRecord latest = _store.Get(plan.Id) ?? plan;
        if (!PlanSecondOpinion.IsOn(latest, step) || step.Files.Count == 0)
        {
            return null;
        }

        string? hubModeReason = null;
        void Note(string detail, string failureClass, string? node = null)
        {
            if (hubModeReason is not null)
                detail = $"{detail} {hubModeReason}";
            StepEventScope reviewAt = StepEventScope.For(plan, step, attempt, tier, null, null, rung, round);
            _store.AddEvent(reviewAt.PlanId, reviewAt.Event(RunEventKind.StepReview, detail) with { Node = node, FailureClass = failureClass });
        }

        List<(string Path, string Content)> files = IndependentReviewers.ReadFilesToReview(latest, step, changedFiles);
        if (files.Count == 0)
        {
            Note("Nothing the step changed could be read, so there was nothing to review.", "Skipped");
            return null;
        }

        string? hub = _services.Fleet?.Nodes.SingleOrDefault(node => !node.Vision && node.Fallback)?.Name;
        string? author = model.ModelNode ?? model.Machine;
        if (hub is not null && !string.Equals(author, hub, StringComparison.OrdinalIgnoreCase) &&
            PlanRecoveryScope.AllowsHubRescue(latest, step))
            hubModeReason = _services.HubModeDeclineReason(latest, step);

        (string reviewerTier, string? reviewer, string? unavailable) = _reviewers.ChooseReviewer(latest, step, model);
        if (reviewer is null)
        {
            Note($"No independent reviewer is available ({unavailable}); the step is accepted on its check.", "Skipped");
            return null;
        }

        string prompt = StepReview.BuildPrompt(latest, step, files);
        IStepSession session = _agent.OpenSession(PlanRunnerToolPolicy.StepReviewRole);
        StepAgentReply reply;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(ReviewTimeLimit);
            using IDisposable? folder = HubProjectFolderScope.For(latest);
            reply = await session.SendAsync(prompt, reviewerTier, reviewer, limit.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            string detail = exception is OperationCanceledException
                ? $"The reviewer ({reviewer}) did not answer within {MachineAssignment.Duration(ReviewTimeLimit)}; the step is accepted on its check."
                : $"The reviewer ({reviewer}) could not be reached: {exception.Message} The step is accepted on its check.";
            _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the step review failed.", plan.Id, step.Id);
            Note(detail, "Unavailable", reviewer);
            return null;
        }

        ReviewVerdict verdict = StepReview.Parse(reply.Text);
        switch (verdict.Kind)
        {
            case ReviewKind.Pass:
                Note($"Reviewed by {reviewer}, which did not write the code: passed. {RunText.Summarize(verdict.Text)}".TrimEnd(), "Passed", reviewer);
                return null;
            case ReviewKind.Fail:
                Note($"Reviewed by {reviewer}, which did not write the code: the step's requirements are not met. {RunText.Summarize(verdict.Text)}", "Failed", reviewer);
                return verdict.Text.Length > 0 ? verdict.Text : "The reviewer did not say what is missing; read the step's text again and check each requirement against the code and the tests.";
            default:
                Note($"The reviewer ({reviewer}) gave no PASS or FAIL: {RunText.Summarize(reply.Text)} The step is accepted on its check.", "NoVerdict", reviewer);
                return null;
        }
    }
}
