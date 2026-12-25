namespace AgentFleet;

/// <summary>
/// Repair rounds: the hub's availability, rolling back a round that left the step worse, and the time a round is allowed. The
/// ladder's moves are in StepRunner.Ladder.cs and a round's messages in StepRunner.Round.cs.
/// </summary>
internal sealed partial class StepRunner
{
    // The attempt was counted when its model call began. A first message that failed before any verdict never started a
    // conversation, so the attempt is given back; a later round of a conversation that did start keeps its attempt.
    private void GiveBackAttempt(string planId, int stepId, int attempt, IStepSession session)
    {
        if (session.HasHistory)
        {
            return;
        }

        Store.Update(planId, current => current.WithStep(stepId, currentStep => currentStep with
        {
            Attempts = Math.Min(currentStep.Attempts, attempt - 1)
        }));
    }

    // The hub rung needs recovery scope, an enabled Hub mode, a hub that is not already the model, and a conversation to continue.
    private bool HubRungAvailable(PlanStep step, string? hub, bool hubAllowed, string? modelNode)
    {
        if (!hubAllowed || hub is null)
        {
            return false;
        }

        if (string.Equals(modelNode, hub, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Without routing information the tier tells: a heavy step on the hub's own tier already runs there.
        return modelNode is not null ||
               !string.Equals(Services.Fleet?.Nodes.SingleOrDefault(node => node.Fallback)?.Tier, step.Tier, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> HubReadyAsync(string hub, CancellationToken cancellationToken) =>
        await ProbeHubAsync(hub, cancellationToken) is { Ready: true };

    // Why the hub cannot take its last try now; null when it can. A hub that is in use by the model lab counts as ready to the health
    // monitor, but it refuses every request until the lab is done, which can take hours.
    private async Task<string?> HubUnavailableReasonAsync(string hub, CancellationToken cancellationToken) =>
        await ProbeHubAsync(hub, cancellationToken) switch
        {
            { Failure: NodeHealthSnapshot.InUseByLabJob } => $"the graphics card of {hub} is in use by the model lab.",
            { Ready: true } => null,
            { Failure: CardInUseFailure } => $"the graphics card of {hub} is in use by another model.",
            { Failure: { } failure } => $"{hub} is not ready ({failure}).",
            _ => $"{hub} is not ready."
        };

    // What a probe records when the graphics card guard refused its question.
    private const string CardInUseFailure = "inference_http_409";

    // The hub's state from a probe made now; null when it could not be asked.
    private async Task<NodeHealthSnapshot?> ProbeHubAsync(string hub, CancellationToken cancellationToken)
    {
        if (Health is null)
        {
            return null;
        }

        try
        {
            return await Health.GetNodeAsync(hub, cancellationToken, forceProbe: true, forceInferenceProbe: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            Logger.LogWarning(exception, "Could not check hub model {Machine} before handing it the step.", hub);
            return null;
        }
    }

    // Puts the project back to the best round's files after a round that left it worse, and writes that into the run log.
    // Null when the files could not be put back (the log then says why); the step goes on from the files as they are.
    private async Task<RollbackNote?> RollBackAsync(LadderRound at, RoundScore worse, RoundOutcome outcome, StepCheckpoint best,
        CancellationToken cancellationToken)
    {
        WorkRestore restored = await Snapshots.RestoreToSnapshotAsync(at.Site.Plan, best.Snapshot, cancellationToken);
        if (restored.Refusal is not null)
        {
            Logger.LogWarning("Plan {PlanId} step {StepId}: round {Round} left the step worse but could not be undone: {Reason}.",
                at.Site.Plan.Id, at.Site.Step.Id, at.Round, restored.Refusal);
            StepEventScope refusedAt = at.Scope;
            Store.AddEvent(refusedAt.PlanId, refusedAt.Event(RunEventKind.RoundRolledBack,
                    $"Round {at.Round} left {worse.Describe()}, worse than round {best.Round}'s {best.Score.Describe()}, but it could not be undone ({restored.Refusal}). The step goes on from the files as they are.")
                with { Node = at.Site.Model.ModelNode, FailureClass = "Refused" });
            return null;
        }

        string[] newFailures = [.. outcome.Signature.Items.Except(best.Names, StringComparer.OrdinalIgnoreCase)];
        string left = restored.Left.Count == 0
            ? string.Empty
            : $" {restored.Left.Count} changed file(s) could not be put back: {string.Join(", ", restored.Left.Take(5))}.";
        string files = restored.Restored.Count == 0 ? "nothing needed putting back" : string.Join(", ", restored.Restored.Take(8)) + (restored.Restored.Count > 8 ? ", ..." : string.Empty);
        string detail = $"Round {at.Round} (rung {at.Rung}) left {worse.Describe()} where round {best.Round} had {best.Score.Describe()}, so it was undone: " +
                        $"{files}, as they were after round {best.Round}.{left}";
        Logger.LogInformation("Plan {PlanId} step {StepId}: {Detail}", at.Site.Plan.Id, at.Site.Step.Id, detail);
        StepEventScope rolledBackAt = at.Scope;
        Store.AddEvent(rolledBackAt.PlanId, rolledBackAt.Event(RunEventKind.RoundRolledBack, detail)
            with
            {
                Node = at.Site.Model.ModelNode,
                FailureClass = "RolledBack",
                FailureSignature = best.Signature,
                FailureSignatureSize = best.Score.Failures,
                FilesChanged = restored.Restored.Count,
                ChangedFiles = restored.Restored,
            });
        return new RollbackNote(new ScoredRound(at.Round, worse), new ScoredRound(best.Round, best.Score), newFailures, restored.Restored);
    }

    private static string NoChangeReason(RoundOutcome outcome)
    {
        string apart = outcome.ChangedFiles.Count > 0 && outcome.MeaningfulFiles.Count == 0 ? " apart from lock or generated files" : string.Empty;
        return outcome.NoOp
            ? $"the last round made no edit and changed no file{apart}"
            : $"the last round left the same failures and changed no file{apart}";
    }

    // The tighter of the step's working time left and the time to the run deadline. The attempt compares it with its own time
    // limit, which depends on the machine its model runs on, and stops the call at it only when it is the shorter of the two.
    private CallLimit LimitFor(PlanRecord plan, TimeSpan worked)
    {
        var limit = new CallLimit(Limits.StepClock - worked, "the step's working time ran out");
        if (plan.RunDeadlineUtc is { } deadline)
        {
            TimeSpan untilDeadline = deadline - Clock.UtcNow();
            if (untilDeadline < limit.Duration)
            {
                limit = new CallLimit(untilDeadline, "the plan's run deadline arrived");
            }
        }

        return limit with { Duration = limit.Duration < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : limit.Duration };
    }
}
