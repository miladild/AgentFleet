using Renci.SshNet.Common;

namespace AgentFleet;

// Repair rounds: the ladder a stuck step climbs, rolling back a worse round and the message for the next one.
internal sealed partial class PlanRunner
{
    // The attempt was counted when its model call began. A first message that failed before any verdict never started a
    // conversation, so the attempt is given back; a later round of a conversation that did start keeps its attempt.
    private void GiveBackAttempt(string planId, int stepId, int attempt, IStepSession session)
    {
        if (session.HasHistory)
        {
            return;
        }

        _store.Update(planId, current => FleetPlanStoreSteps.With(current, stepId, currentStep => currentStep with
        {
            Attempts = Math.Min(currentStep.Attempts, attempt - 1)
        }));
    }

    private PlanRunEvent[] StepEventsSinceRetry(string planId, int stepId)
    {
        PlanRunEvent[] events = (_store.Get(planId)?.Events ?? []).ToArray();
        return events.Skip(RetryBoundary(events, stepId) + 1).Where(runEvent => runEvent.StepId == stepId).ToArray();
    }

    private bool HubRescueAllowed(PlanRecord plan, PlanStep step) =>
        PlanRecoveryScope.AllowsHubRescue(plan, step) && (_modeService is null || _modeService.Mode == FleetMode.Aggressive);

    private string? HubModeDeclineReason(PlanRecord plan, PlanStep step) =>
        PlanRecoveryScope.AllowsHubRescue(plan, step) && _modeService?.Mode == FleetMode.Conservative
            ? "Hub rescue is off while Hub mode is Conservative."
            : null;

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
               !string.Equals(_fleetOptions?.Nodes.SingleOrDefault(node => node.Fallback)?.Tier, step.Tier, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<bool> HubReadyAsync(string hub, CancellationToken cancellationToken)
    {
        if (_healthMonitor is null)
        {
            return false;
        }

        try
        {
            return (await _healthMonitor.GetNodeAsync(hub, cancellationToken, forceProbe: true, forceInferenceProbe: true)).Ready;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not check hub model {Machine} before climbing the repair ladder.", hub);
            return false;
        }
    }

    /// <summary>
    /// Acts on a ladder decision that is not "another round": climbs to rung 2 (the same conversation on the hub) or rung 3
    /// (a fresh conversation), or gives up. The hub is only used when recovery scope and Hub mode allow it and its inference
    /// answers right now; otherwise rung 3 is a fresh conversation on the workers, and the reason says so.
    /// </summary>
    private async Task<(int Rung, int RoundsInRung, string? ModelOverride, bool ConversationOver, bool GaveUp, string? Handover)> MoveAsync(
        PlanRecord plan,
        PlanStep step,
        RepairDecision decision,
        int rung,
        int attempt,
        string tier,
        ModelAttemptResult model,
        string? modelOverride,
        string? workspaceOverride,
        string? hub,
        bool hubAllowed,
        CancellationToken cancellationToken)
    {
        if (decision.Move == RepairMove.GiveUp)
        {
            return (rung, 0, modelOverride, true, true, null);
        }

        if (decision.Move == RepairMove.ContinueOnHub && !await HubReadyAsync(hub!, cancellationToken))
        {
            decision = new RepairDecision(RepairMove.FreshConversation, RepairLadder.FreshRung,
                $"{decision.Why}; the hub did not answer a probe, so this stays on the workers");
        }

        string? newOverride = await ClimbAsync(plan, step, decision, rung, attempt, tier, modelOverride, workspaceOverride ?? model.Machine, model.ModelNode, hub, hubAllowed, cancellationToken);
        string? handover = decision.Move == RepairMove.ContinueOnHub
            ? "A more capable model (the hub) has taken over this conversation because the earlier rounds did not get the check passing. Find the root cause first, then fix it."
            : null;
        return (decision.ToRung, 0, newOverride, decision.Move == RepairMove.FreshConversation, false, handover);
    }

    // Writes the climb into the run log and returns the model machine the new rung uses.
    private async Task<string?> ClimbAsync(
        PlanRecord plan,
        PlanStep step,
        RepairDecision decision,
        int fromRung,
        int attempt,
        string tier,
        string? modelOverride,
        string? workspace,
        string? currentModel,
        string? hub,
        bool hubAllowed,
        CancellationToken cancellationToken)
    {
        string? target = modelOverride;
        if (decision.Move == RepairMove.ContinueOnHub)
        {
            target = hub;
        }
        else if (decision.Move == RepairMove.FreshConversation)
        {
            // Rung 3 uses the hub when the plan allows it and it answers; otherwise whatever machine routing gives.
            bool onHub = string.Equals(modelOverride, hub, StringComparison.OrdinalIgnoreCase) && modelOverride is not null;
            if (hubAllowed && hub is not null && (onHub || await HubReadyAsync(hub, cancellationToken)))
            {
                target = hub;
            }
            else if (onHub)
            {
                target = null;
            }
        }

        string where = target ?? currentModel ?? "the machine routing picks";
        string detail = $"Climbing from rung {fromRung} ({RepairLadder.Name(fromRung)}) to rung {decision.ToRung} ({RepairLadder.Name(decision.ToRung)}) on {where}: {decision.Why}.";
        if (hub is not null && HubModeDeclineReason(plan, step) is { } modeReason)
            detail += $" {modeReason}";
        _logger.LogInformation("Plan {PlanId} step {StepId}: {Detail}", plan.Id, step.Id, detail);
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RungChanged, tier, node: target, detail: detail,
            modelNode: target, workspaceNode: workspace, rung: decision.ToRung);
        return target;
    }

    private string BuildRepairMessage(PlanRecord plan, PlanStep step, string? failure, int round, RoundOutcome? last, string? handover,
        RollbackNote? rollback = null, string? node = null)
    {
        IReadOnlyList<string> current = last is not null
            ? last.Signature.Items
            : PlanFailure.FailureSignature(failure).Items;
        IReadOnlyList<string> previous = last is null ? [] : RepairMessages.FailingNames(last.PreviousSignature);
        return RepairMessages.Build(plan, step, failure ?? string.Empty, round, previous, current, last?.SameAsPrevious ?? false,
            last is { FilesKnown: true } ? last.ChangedFiles : null, handover, rollback,
            ContextPacketFor(plan, step, failure, rollback, node));
    }

    // The packet for a repair round (null when it is switched off, or the project folder or the check's output is not there to read).
    // A fresh conversation's first message already holds the step's text, and its brief tells the earlier rounds, so its packet
    // leaves both out. A small window gets no packet at all: the first message and the newest follow-up are never shortened,
    // and with copies of the files in them nothing else fitted; what failed is said without it and the files are a tool call away.
    private string? ContextPacketFor(PlanRecord plan, PlanStep step, string? failure, RollbackNote? rollback, string? node,
        bool fresh = false)
    {
        if (!_harness.EnableContextPacket || string.IsNullOrWhiteSpace(failure) || string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return null;
        }

        string key = $"{plan.Id}:{step.Id}";
        int? window = ContextWindowOf(node, step.Tier);
        if (SmallWindow(window))
        {
            return null;
        }

        try
        {
            return RepairPacket.Build(plan, step, failure, _filesAtStart.GetValueOrDefault(key) ?? [],
                _contentAtStart.GetValueOrDefault(key) ?? new Dictionary<string, string>(), _harness.EnableRevertNotes ? rollback : null,
                fresh ? [] : RepairMessages.TriedLines(StepEventsSinceRetry(plan.Id, step.Id)),
                MachineProfile.PacketTokenBudget(window, _harness.MaxPacketTokens), showStep: !fresh);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Plan {PlanId} step {StepId}: the repair packet could not be read; the round goes on without it.", plan.Id, step.Id);
            return null;
        }
    }

    private static bool SmallWindow(int? window) => window is { } tokens && tokens <= MachineProfile.SmallWindow;

    // The configured context window of a machine, or of the smallest machine of the tier while none is chosen yet. Null when no
    // window is set for it.
    private int? ContextWindowOf(string? node, string tier) =>
        _fleetOptions?.Nodes
            .Where(candidate => node is null
                ? !candidate.Vision && string.Equals(candidate.Tier, tier, StringComparison.OrdinalIgnoreCase)
                : string.Equals(candidate.Name, node, StringComparison.OrdinalIgnoreCase))
            .Min(candidate => candidate.ContextLength);

    /// <summary>The best state the step's project has been in, as the approved check saw it, and the files as they were then.</summary>
    private sealed record StepCheckpoint(
        int Rung,
        int Round,
        RoundScore Score,
        string Signature,
        IReadOnlyList<string> Names,
        string? Output,
        PlanTools.WorkSnapshot Snapshot);

    // Puts the project back to the best round's files after a round that left it worse, and writes that into the run log.
    // Null when the files could not be put back (the log then says why); the step goes on from the files as they are.
    private async Task<RollbackNote?> RollBackAsync(
        PlanRecord plan,
        PlanStep step,
        int attempt,
        string tier,
        ModelAttemptResult model,
        int rung,
        int round,
        RoundScore worse,
        RoundOutcome outcome,
        StepCheckpoint best,
        CancellationToken cancellationToken)
    {
        PlanTools.WorkRestore restored = await _tools.RestoreToSnapshotAsync(plan, best.Snapshot, cancellationToken);
        if (restored.Refusal is not null)
        {
            _logger.LogWarning("Plan {PlanId} step {StepId}: round {Round} left the step worse but could not be undone: {Reason}.",
                plan.Id, step.Id, round, restored.Refusal);
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RoundRolledBack, tier, node: model.ModelNode,
                detail: $"Round {round} left {worse.Describe()}, worse than round {best.Round}'s {best.Score.Describe()}, but it could not be undone ({restored.Refusal}). The step goes on from the files as they are.",
                modelNode: model.ModelNode, workspaceNode: model.Machine, failureClass: "Refused", rung: rung, round: round);
            return null;
        }

        string[] newFailures = outcome.Signature.Items.Except(best.Names, StringComparer.OrdinalIgnoreCase).ToArray();
        string left = restored.Left.Count == 0
            ? string.Empty
            : $" {restored.Left.Count} changed file(s) could not be put back: {string.Join(", ", restored.Left.Take(5))}.";
        string files = restored.Restored.Count == 0 ? "nothing needed putting back" : string.Join(", ", restored.Restored.Take(8)) + (restored.Restored.Count > 8 ? ", ..." : string.Empty);
        string detail = $"Round {round} (rung {rung}) left {worse.Describe()} where round {best.Round} had {best.Score.Describe()}, so it was undone: " +
                        $"{files}, as they were after round {best.Round}.{left}";
        _logger.LogInformation("Plan {PlanId} step {StepId}: {Detail}", plan.Id, step.Id, detail);
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RoundRolledBack, tier, node: model.ModelNode, detail: detail,
            modelNode: model.ModelNode, workspaceNode: model.Machine, failureClass: "RolledBack", failureSignature: best.Signature,
            failureSignatureSize: best.Score.Failures, filesChanged: restored.Restored.Count, rung: rung, round: round,
            changedFiles: restored.Restored);
        return new RollbackNote(round, worse, best.Round, best.Score, newFailures, restored.Restored);
    }

    private static string NoChangeReason(RoundOutcome outcome)
    {
        string apart = outcome.ChangedFiles.Count > 0 && outcome.MeaningfulFiles.Count == 0 ? " apart from lock or generated files" : string.Empty;
        return outcome.NoOp
            ? $"the last round made no edit and changed no file{apart}"
            : $"the last round left the same failures and changed no file{apart}";
    }

    private static bool StepNames(PlanRecord plan, PlanStep step, string relative)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return false;
        }

        string full = Path.GetFullPath(Path.Combine(plan.WorkingDirectory, relative.Replace('/', Path.DirectorySeparatorChar)));
        return FleetPlanContext.DeclaredPaths(plan, step).Any(declared => FleetPlanContext.Names(declared, full));
    }

    /// <summary>What one round did, as the repair ladder reads it.</summary>
    private sealed record RoundOutcome(
        FailureClass Class,
        FailureFingerprint Signature,
        string? PreviousSignature,
        IReadOnlyList<string> ChangedFiles,
        IReadOnlyList<string> MeaningfulFiles,
        bool FilesKnown,
        bool EditToolCalled)
    {
        public bool SameAsPrevious => PreviousSignature is not null && Signature.Size > 0 &&
            string.Equals(PreviousSignature, Signature.Value, StringComparison.Ordinal);

        // Where git could not tell, an edit tool call stands for "changed something". Lock files and build caches do not count.
        public bool Changed => FilesKnown ? MeaningfulFiles.Count > 0 : EditToolCalled;

        public bool NoOp => !EditToolCalled && !Changed;

        public bool Stall => SameAsPrevious && !Changed;

        public bool NoChange => NoOp || Stall;
    }

    /// <summary>A model call is stopped sooner than the usual attempt timeout when the step or the plan is about to run out of time.</summary>
    /// <param name="Reason">Said in the run log: why the call was stopped when it was ("the step's working time ran out").</param>
    private sealed record CallLimit(TimeSpan Duration, string Reason);

    private CallLimit? LimitFor(PlanRecord plan, TimeSpan worked)
    {
        CallLimit? limit = null;
        TimeSpan left = _stepClock - worked;
        if (left < _attemptTimeout)
        {
            limit = new CallLimit(left, "the step's working time ran out");
        }

        if (plan.RunDeadlineUtc is { } deadline)
        {
            TimeSpan untilDeadline = deadline - _utcNow();
            if (untilDeadline < (limit?.Duration ?? _attemptTimeout))
            {
                limit = new CallLimit(untilDeadline, "the plan's run deadline arrived");
            }
        }

        return limit is null ? null : limit with { Duration = limit.Duration < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : limit.Duration };
    }

    /// <summary>The conversation a model call belongs to, and where on the repair ladder it is.</summary>
    /// <param name="RepairMessage">The follow-up to send; null when the conversation has to be told the whole task.</param>
    /// <param name="Brief">What the rounds before this conversation tried, for a fresh conversation after them.</param>
    private sealed record RoundContext(IStepSession Session, int Rung, int Round, string? RepairMessage = null, string? Brief = null,
        bool BriefIsPacket = false, bool Rewrite = false, bool VerifyOnly = false);

    private const string InfiniteLoopSentence = "A program or test that never ends is usually an infinite loop " +
        "(for example while (true) without a limit) or a wait that never completes. Make it finish.";

    private const string TestRunHint = "The test run did not end. A test that starts a server, a timer or a connection must close it in a finally block " +
        "(or an after hook): when an assertion fails before the close, the open handle keeps the process alive and hides the failure. " +
        "Close everything in finally, then fix the failing assertion shown above.";

    // The failure of a check whose command was killed at the timeout. What it printed before the kill is the evidence: a test run
    // prints its failing assertion before the process hangs, and the retry cannot see that unless the failure carries it.
    internal static string TimedOutCheckFailure(TimeSpan timeout, string? partialOutput, string? projectRoot, string? rerunOutput = null)
    {
        string failure = $"Error: command exceeded the {timeout.TotalSeconds:0}s timeout and was killed.\n\n";
        if (string.IsNullOrWhiteSpace(partialOutput)) return failure + "The check never finished. " + InfiniteLoopSentence;

        string printed = "\n\n--- output before it was killed ---\n" +
            PlanTools.ShortenCheckOutput(FailureLocation.ProjectRelative(partialOutput, projectRoot));
        if (PlanFailure.IsTestRunOutput(partialOutput))
        {
            string again = string.IsNullOrWhiteSpace(rerunOutput)
                ? string.Empty
                : "\n\n--- the same command run again with the test runner forced to exit, so the errors print ---\n" +
                  PlanTools.ShortenCheckOutput(FailureLocation.ProjectRelative(rerunOutput, projectRoot));
            return failure + "The check never finished." + printed + again + "\n\n" + TestRunHint;
        }

        return failure + "The check never finished. " + InfiniteLoopSentence + printed;
    }

    /// <summary>
    /// What is worth saying again to a model whose step failed, from the step and the failure: used by the first prompt of
    /// a fresh conversation and by every follow-up message of a round.
    /// </summary>
    internal static IEnumerable<string> RetryHints(PlanStep step, string failure) =>
        PlanStepPromptProvider.RetryHints(step, failure);

    internal static string BuildPrompt(
        PlanRecord plan,
        PlanStep step,
        int attempt,
        string? lastFailure,
        string? fileContext = null,
        bool parallelGroup = false,
        bool durableContext = false,
        string? retryRoute = null,
        bool workerWorkspace = false,
        string? workerMachine = null,
        string? workerPlatform = null,
        string? brief = null,
        bool stepGuidance = false)
    {
        return PlanStepPromptParts.Create(plan, step, parallelGroup, workerWorkspace, workerMachine).Text;
    }

    /// <summary>
    /// Said to a model carrying out a step, in the first prompt, every repair message and the nudge. Measured on a 9B worker
    /// that was shown its failing tests: half of its turns wrote an analysis ("let me recount... wait...") until the 4096-token
    /// limit and called no tool (one to two minutes lost each time, then a round that changed nothing); with this sentence none
    /// did, and every turn began with a tool call within seconds.
    /// </summary>
    internal const string ActFirst = PlanStepPromptProvider.ActFirst;
}
