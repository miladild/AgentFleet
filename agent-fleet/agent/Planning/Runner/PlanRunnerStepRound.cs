namespace AgentFleet;

// What one round of a step is sent, and what is kept of what it did.
internal sealed partial class PlanRunner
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
            if (IsTestsStep(step)) repairMessage = PlanTestsStepPrompt.Append(repairMessage, plan.Requirements);
            return (repairMessage, null, false);
        }

        if (RepairMessages.Brief(StepEventsSinceRetry(plan.Id, step.Id),
                SmallWindow(ContextWindowOf(answering, step.Tier)) ? RepairMessages.SmallWindowRounds : RepairMessages.BriefRounds)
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
        _store.Update(plan.Id, current => FleetPlanStoreSteps.With(current, moved.Id,
            currentStep => currentStep with { Machine = alternate }));
        return (_store.Get(plan.Id)!, moved);
    }
}
