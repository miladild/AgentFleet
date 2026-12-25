namespace AgentFleet;

/// <summary>
/// The rules a passing check still has to pass before its step is accepted: the listed files it left untouched, the files
/// the plan does not name, the whole-project check, the added parts that nothing uses and the debugging output.
/// </summary>
internal sealed partial class StepAcceptance
{
    private readonly IStepRoundQueries _store;
    private readonly PlanGitRepository _git;
    private readonly PlanStepRunner _commands;
    private readonly PlanLeftoverCleaner _leftovers;
    private readonly PlanWorkSnapshots _snapshots;
    private readonly PlanRunnerOptions _options;
    private readonly ILogger _logger;
    private readonly StepBaselines _baselines;
    private readonly StepRoundLog _events;

    /// <summary>
    /// The acceptance rules of one runner. They read the store, the plan tools, the step baselines and the runner's options
    /// directly, and write their run-log events through the step round log, so the rules can be read and debugged on their own.
    /// </summary>
    internal StepAcceptance(PlanRunnerCore core, StepBaselines baselines, StepRoundLog events)
    {
        _store = core.Store;
        _git = core.Tools.Git;
        _commands = core.Tools.Commands;
        _leftovers = core.Tools.Leftovers;
        _snapshots = core.Tools.Snapshots;
        _options = core.Options;
        _logger = core.Logger;
        _baselines = baselines;
        _events = events;
    }

    // The passing round the rules look at: the step and its model attempt, the round's run-log scope, and the files it changed.
    private sealed record AcceptedRound(PlanRecord Plan, PlanStep Step, ModelAttemptResult Model, StepEventScope At, bool IsFinalValidation,
        IReadOnlyList<string> ChangedFiles);

    /// <summary>
    /// The rules a passing check still has to get through before the step is accepted: listed files left as they were, new
    /// files the plan does not name, the whole-project check, added parts that nothing uses and debugging output. Each may send the step back for one more
    /// round. ChargedSendBack: that round counts against the rung.
    /// </summary>
    internal async Task<(StepCompletion Result, bool ChargedSendBack)> ApplyAcceptanceRulesAsync(RepairRound round, IReadOnlyList<string> changedFiles,
        FinalCheckFailure? finalCheckFailure, StepCompletion result, CancellationToken cancellationToken)
    {
        var accepted = new AcceptedRound(round.Site.Plan, round.Site.Step, round.Site.Model, round.Scope, round.IsFinalValidation, changedFiles);
        (result, bool chargedSendBack) = await ApplyUntouchedRuleAsync(accepted, result, cancellationToken);
        if (result.Done)
        {
            await RemoveScratchFilesAsync(accepted, cancellationToken);
        }

        result = ApplyUnlistedRule(accepted, result);
        result = ApplySkeletonRule(accepted, result);

        // A passing step whose whole-project check failed gets one round too, once per attempt (see StepAcceptance.FinalCheck).
        // It comes before the review, so a step sent back for it is not reviewed first.
        if (finalCheckFailure is not null)
        {
            (result, bool finalSendBack) = WithFinalCheckRound(new LadderRound(round.Site, round.Rung, round.Round), result, finalCheckFailure);
            chargedSendBack |= finalSendBack;
        }

        result = await ApplyUnusedAdditionsRuleAsync(accepted, result, cancellationToken);
        result = await ApplyDebugOutputRuleAsync(accepted, result, cancellationToken);
        return (result, chargedSendBack);
    }

    // A passing check does not finish a step that left a file it lists as it was: the worker gets one more round in this
    // conversation, once per attempt. If a listed file is still untouched after that round, the step is sent back too,
    // unless the round's report_blocker names the file (see UntouchedListedFilesAsync). It comes before the review, so a
    // step sent back for it is not reviewed first.
    // A step one of these rules sends back for its first (extra) round is not charged to the rung: the rounds the ladder counts
    // are for a check that fails, and a worker that passed its check should not lose a repair round to a rule's one message.
    private async Task<(StepCompletion Result, bool ChargedSendBack)> ApplyUntouchedRuleAsync(AcceptedRound round, StepCompletion result,
        CancellationToken cancellationToken)
    {
        PlanRecord plan = round.Plan;
        PlanStep step = round.Step;
        ModelAttemptResult model = round.Model;
        // The edit check asks for the report_blocker inside the round already, so the first passing round is judged with it too.
        IReadOnlyList<string> untouched = result.Done
            ? NotNamedByBlocker(await UntouchedListedFilesAsync(plan, step, round.IsFinalValidation, cancellationToken), model.Blocker)
            : [];

        // A worker told this many times that keeps passing its check is not sent round the ladder again: the step is taken
        // and the files it left are named, so a file that needed no change does not cost the whole ladder.
        if (untouched.Count > 0 && UntouchedSendBacksGiven(plan, step) >= _options.Harness.UntouchedSendBacks)
        {
            _events.Record(round.At, UntouchedAcceptedKind,
                $"The check passed again and these listed files are still unchanged after {_options.Harness.UntouchedSendBacks} send-backs: {string.Join(", ", untouched)}. The step is accepted with them named.");
            return (result with { Restored = RunText.JoinNotes(result.Restored ?? string.Empty, $"Listed files left unchanged: {string.Join(", ", untouched)}.") }, false);
        }

        if (untouched.Count > 0 && !_store.RoundWritten(plan.Id, step.Id, round.At.Attempt, UntouchedRoundKind))
        {
            string note = UntouchedFileRules.Message(untouched);
            _events.Record(round.At, UntouchedRoundKind,
                $"The check passed, but these listed files were not changed: {string.Join(", ", untouched)}. The worker gets one more round before the step is accepted.");
            return (new StepCompletion(false, note, note, result.Restored), false);
        }

        if (untouched.Count > 0)
        {
            string note = StillUntouchedMessage(untouched);
            _events.Record(round.At, UntouchedSentBackKind, $"Still unchanged after the extra round: {string.Join(", ", untouched)}. The step is sent back.");
            return (new StepCompletion(false, note, note, result.Restored), true);
        }

        return (result, false);
    }

    // Files the step left behind that the plan does not name get one extra round too, once per attempt (see UnlistedNewFiles).
    // A step the untouched rule just sent back is not given a second message in the same round.
    private StepCompletion ApplyUnlistedRule(AcceptedRound round, StepCompletion result)
    {
        IReadOnlyList<string> unlisted = result.Done && !_store.RoundWritten(round.Plan.Id, round.Step.Id, round.At.Attempt, UnlistedRoundKind)
            ? UnlistedNewFiles(round.Plan, round.Step, round.IsFinalValidation)
            : [];
        if (unlisted.Count == 0)
        {
            return result;
        }

        string note = UnlistedFilesMessage(unlisted);
        _events.Record(round.At, UnlistedRoundKind,
            $"The check passed, but these files were created and are not part of this step: {UnlistedNames(unlisted)}. The worker gets one more round before the step is accepted.",
            unlisted);
        return new StepCompletion(false, note, note, result.Restored);
    }

    // Debugging output the step left in its changed files gets one more round too, once per attempt (see DebugOutputLinesAsync).
    // It comes after the rules above, so a step any of them sent back is looked at on its next passing check. Lines
    // still there after that round are named in the step-done note, which reads the completion's note.
    private async Task<StepCompletion> ApplyDebugOutputRuleAsync(AcceptedRound round, StepCompletion result, CancellationToken cancellationToken)
    {
        IReadOnlyList<DebugLine> debugLines = result.Done
            ? await DebugOutputLinesAsync(round.Plan, round.Step, round.At.Attempt, round.ChangedFiles, cancellationToken)
            : [];
        if (debugLines.Count == 0)
        {
            return result;
        }

        if (DebugRoundGiven(round.Plan, round.Step, round.At.Attempt))
        {
            return result with { Restored = RunText.JoinNotes(result.Restored ?? string.Empty, $"Debug output still in: {DebugLocations(debugLines)}.") };
        }

        string note = DebugOutputMessage(debugLines);
        _events.Record(round.At, DebugOutputRoundKind,
            $"The check passed, but these lines print debugging output: {DebugLocations(debugLines)}. The worker gets one more round before the step is accepted.");
        return new StepCompletion(false, note, note, result.Restored);
    }
}
