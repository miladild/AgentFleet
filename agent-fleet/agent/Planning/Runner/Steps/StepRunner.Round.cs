namespace AgentFleet;

/// <summary>
/// What one round of a step is sent to the model, and what of the round's result is kept for the rounds after it.
/// </summary>
internal sealed partial class StepRunner
{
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
        Store.Update(plan.Id, current => current.WithStep(moved.Id,
            currentStep => currentStep with { Machine = alternate }));
        return (Store.Get(plan.Id)!, moved);
    }

    // The next feedback with the note of a streak of the same infrastructure outcome, when there is one.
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

    private sealed partial class StepRun
    {
        /// <summary>
        /// What a round is sent. A conversation that goes on gets the failed check back; a new one after earlier rounds gets a
        /// brief of them, with the packet where it fits. All empty for a first round.
        /// </summary>
        private (string? RepairMessage, string? Brief, bool BriefHasPacket) ComposeRoundMessage(int round, string? answering)
        {
            if (Conversation.HasHistory)
            {
                string repairMessage = BuildRepairMessage(round, answering);
                if (Options.IsTestFirstTestsStep(_step)) repairMessage = PlanTestsStepPrompt.Append(repairMessage, _plan.Requirements);
                return (repairMessage, null, false);
            }

            if (RepairMessages.Brief(Store.StepEventsSinceRetry(_plan.Id, _step.Id),
                    PlanRunnerServices.SmallWindow(Services.ContextWindowOf(answering, _step.Tier)) ? RepairMessages.SmallWindowRounds : RepairMessages.BriefRounds)
                is not { Length: > 0 } earlierRounds)
            {
                return (null, null, false);
            }

            string? packet = ContextPacketFor(answering, fresh: true);
            return (null, packet is null ? earlierRounds : packet + "\n" + earlierRounds, packet is not null);
        }

        // The message that tells a conversation which check failed, with the tried lines, the rollback note and the packet where it fits.
        private string BuildRepairMessage(int round, string? node)
        {
            IReadOnlyList<string> current = _lastRound is not null
                ? _lastRound.Signature.Items
                : PlanFailure.FailureSignature(_lastFailure).Items;
            IReadOnlyList<string> previous = _lastRound is null ? [] : RepairMessages.FailingNames(_lastRound.PreviousSignature);
            return RepairMessages.Build(_plan, _step,
                new RepairSubject(_lastFailure ?? string.Empty, round, ContextPacketFor(node), _handover, _rollback,
                    HintsFor(_lastFailure)),
                new RoundComparison(previous, current, _lastRound?.SameAsPrevious ?? false,
                    _lastRound is { FilesKnown: true } ? _lastRound.ChangedFiles : null));
        }

        // The hints for well-known failures, and the way out when the fixed tests stay red in the same way: a test may be wrong, and only the model can say so.
        private IReadOnlyList<string> HintsFor(string? failure)
        {
            IReadOnlyList<string> known = KnownFailureHints.Select(failure, _hintsGiven, TestRunnerKind.UsesNodeRunner(_plan.WorkingDirectory, _step.Verify));
            bool fixedTestsStayRed = _lastRound is { SameAsPrevious: true } && Options.TestFirst == TestFirstMode.On &&
                !Options.IsTestFirstTestsStep(_step) && _plan.FrozenTests is { Count: > 0 };
            return fixedTestsStayRed ? [.. known, TestDispute.WhenTheSameTestsStayRed] : known;
        }

        // The packet for a repair round (null when it is switched off, or the project folder or the check's output is not there to read).
        // A fresh conversation's first message already holds the step's text, and its brief tells the earlier rounds, so its packet
        // leaves both out. A small window gets no packet at all: the first message and the newest follow-up are never shortened,
        // and with copies of the files in them nothing else fitted; what failed is said without it and the files are a tool call away.
        private string? ContextPacketFor(string? node, bool fresh = false)
        {
            if (!Harness.EnableContextPacket || string.IsNullOrWhiteSpace(_lastFailure) || string.IsNullOrWhiteSpace(_plan.WorkingDirectory))
            {
                return null;
            }

            int? window = Services.ContextWindowOf(node, _step.Tier);
            if (PlanRunnerServices.SmallWindow(window))
            {
                return null;
            }

            try
            {
                return RepairPacket.Build(new FailedStep(_plan, _step, _lastFailure),
                    new StepStartFiles(Baselines.FilesAtStart(_plan, _step) ?? new HashSet<string>(),
                        Baselines.ContentAtStart(_plan, _step) ?? new Dictionary<string, string>()),
                    new RepairHistory(Harness.EnableRevertNotes ? _rollback : null,
                        fresh ? [] : RepairMessages.TriedLines(Store.StepEventsSinceRetry(_plan.Id, _step.Id))),
                    new PacketOptions(MachineProfile.PacketTokenBudget(window, Harness.MaxPacketTokens), ShowStep: !fresh));
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                Logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the repair packet could not be read; the round goes on without it.", _plan.Id, _step.Id);
                return null;
            }
        }
    }
}
