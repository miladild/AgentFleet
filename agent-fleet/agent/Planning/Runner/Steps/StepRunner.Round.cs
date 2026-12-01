namespace AgentFleet;

// What one round of a step is sent, and what is kept of what it did.
internal sealed partial class StepRunner
{
    /// <summary>
    /// What a round is sent. A rewrite asks for the files whole; a conversation that goes on gets the failed check back;
    /// a new one after earlier rounds gets a brief of them, with the packet where it fits. All empty for a first round.
    /// </summary>
    private (string? RepairMessage, string? Brief, bool BriefHasPacket) ComposeRoundMessage(PlanRecord plan, PlanStep step, bool rewrite,
        IStepSession conversation, string? lastFailure, int round, RoundOutcome? lastRound, string? handover, RollbackNote? rollback,
        string? answering)
    {
        if (rewrite)
        {
            return (RewriteMessage(plan, step, lastFailure!), null, false);
        }

        if (conversation.HasHistory)
        {
            string repairMessage = BuildRepairMessage(plan, step, lastFailure, round, lastRound, handover, rollback, answering);
            if (_options.IsTestFirstTestsStep(step)) repairMessage = PlanTestsStepPrompt.Append(repairMessage, plan.Requirements);
            return (repairMessage, null, false);
        }

        if (RepairMessages.Brief(_store.StepEventsSinceRetry(plan.Id, step.Id),
                PlanRunnerServices.SmallWindow(_services.ContextWindowOf(answering, step.Tier)) ? RepairMessages.SmallWindowRounds : RepairMessages.BriefRounds)
            is not { Length: > 0 } earlierRounds)
        {
            return (null, null, false);
        }

        string? packet = ContextPacketFor(plan, step, lastFailure, rollback, answering, fresh: true);
        return (null, packet is null ? earlierRounds : packet + "\n" + earlierRounds, packet is not null);
    }

    /// <summary>
    /// A step whose chosen worker is replaced keeps the replacement, so a later restart goes on using it. A step with no
    /// chosen worker is left as it is.
    /// </summary>
    private (PlanRecord Plan, PlanStep Step) KeepReplacementMachine(PlanRecord plan, PlanStep step, string alternate)
    {
        if (step.Machine is null)
        {
            return (plan, step);
        }

        PlanStep moved = step with { Machine = alternate };
        _store.Update(plan.Id, current => current.WithStep(moved.Id,
            currentStep => currentStep with { Machine = alternate }));
        return (_store.Get(plan.Id)!, moved);
    }

    /// <summary>Keeps the best state of a step, or undoes a round that left it worse.</summary>
    private async Task<(StepCheckpoint? Best, RollbackNote? Rollback, string? LastFailure)> KeepBestOrRollBackAsync(PlanRecord plan,
        PlanStep step, int attempt, string tier, ModelAttemptResult model, int rung, int round, bool checkPassed, WorkChange change,
        StepCompletion result, RoundOutcome outcome, StepCheckpoint? best, string? lastFailure, CancellationToken cancellationToken)
    {
        // The best state the project has been in so far is kept; a round that leaves it worse is undone before the
        // next one, so a repair loop cannot end up further from passing than it has been. A round whose own check passed
        // is left out: an extra round it was given (the whole-project check, debugging output) puts a message in its
        // completion, and that message is not a check output, so its failures are not a score the round can be judged by.
        if (checkPassed || change.After is not { } after || RoundScore.Of(outcome.Signature, result.Output ?? result.Message) is not { } score)
        {
            return (best, null, lastFailure);
        }

        if (best is null || !score.IsWorseThan(best.Score))
        {
            return (new StepCheckpoint(rung, round, score, outcome.Signature.Value, outcome.Signature.Items, lastFailure, after), null, lastFailure);
        }

        RollbackNote? rollback = await RollBackAsync(plan, step, attempt, tier, model, rung, round, score, outcome, best, cancellationToken);
        return (best, rollback, rollback is null ? lastFailure : best.Output);
    }

    /// <summary>The next feedback with the note of a streak of the same infrastructure outcome, when there is one.</summary>
    private static string? WithStuckNote(string? lastFailure, StuckDecision stuck, bool endsConversation)
    {
        if (stuck.Action == StuckAction.Note)
        {
            return $"{lastFailure}\n\n{stuck.Note}";
        }

        if (stuck.Action != StuckAction.Stop)
        {
            return lastFailure;
        }

        // The sentence that says the conversation ends is left out when it does not.
        string diagnosis = endsConversation ? stuck.Note! : stuck.Note!.Replace(" " + StuckStepGuard.StopSentence, string.Empty, StringComparison.Ordinal);
        return $"{diagnosis}\n\n{lastFailure}";
    }
}
