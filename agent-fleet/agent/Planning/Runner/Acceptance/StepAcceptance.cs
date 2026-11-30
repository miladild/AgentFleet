namespace AgentFleet;

// What a passing check still has to get through before its step is done.
internal sealed partial class StepAcceptance
{
    private readonly FleetPlanStore _store;
    private readonly PlanTools _tools;
    private readonly HarnessOptions _harness;
    private readonly ILogger _logger;
    private readonly StepBaselines _baselines;
    private readonly Action<StepEventScope, string, string, IReadOnlyList<string>?> _record;
    private readonly Func<PlanRecord, PlanStep, int, string, bool> _written;
    private readonly Func<PlanStep, bool> _isTestsStep;
    private readonly Func<string, int, PlanRunEvent[]> _stepEventsSinceRetry;
    private readonly Func<PlanRecord, PlanTools.WorkSnapshot?, CancellationToken, Task<PlanRunner.WorkChange>> _changedFilesSince;
    private readonly Func<PlanRecord, PlanStep, int, string[]> _strayFiles;

    /// <summary>
    /// The acceptance rules of one runner. The runner keeps its own run-log writer, extra-round check, tests-step predicate,
    /// step-event reader, changed-files helper and stray-file reader; they are passed in here, so the rules can be read and
    /// debugged on their own.
    /// </summary>
    internal StepAcceptance(FleetPlanStore store, PlanTools tools, HarnessOptions harness, ILogger logger, StepBaselines baselines,
        Action<StepEventScope, string, string, IReadOnlyList<string>?> record,
        Func<PlanRecord, PlanStep, int, string, bool> written,
        Func<PlanStep, bool> isTestsStep,
        Func<string, int, PlanRunEvent[]> stepEventsSinceRetry,
        Func<PlanRecord, PlanTools.WorkSnapshot?, CancellationToken, Task<PlanRunner.WorkChange>> changedFilesSince,
        Func<PlanRecord, PlanStep, int, string[]> strayFiles)
    {
        _store = store;
        _tools = tools;
        _harness = harness;
        _logger = logger;
        _baselines = baselines;
        _record = record;
        _written = written;
        _isTestsStep = isTestsStep;
        _stepEventsSinceRetry = stepEventsSinceRetry;
        _changedFilesSince = changedFilesSince;
        _strayFiles = strayFiles;
    }

    // Appends a run-log event for a step round, through the runner's writer.
    private void Record(StepEventScope at, string kind, string detail, IReadOnlyList<string>? changedFiles = null) =>
        _record(at, kind, detail, changedFiles);

    // Whether the one extra round of this kind already ran for the step in this attempt.
    private bool Written(PlanRecord plan, PlanStep step, int attempt, string kind) => _written(plan, step, attempt, kind);

    // Whether the step is the tests step of test-first mode.
    private bool IsTestsStep(PlanStep step) => _isTestsStep(step);

    // The run-log events of a step since its last retry by hand.
    private PlanRunEvent[] StepEventsSinceRetry(string planId, int stepId) => _stepEventsSinceRetry(planId, stepId);

    // What changed in the project since a work snapshot, through the runner's helper.
    private Task<PlanRunner.WorkChange> ChangedFilesSinceAsync(PlanRecord plan, PlanTools.WorkSnapshot? before, CancellationToken cancellationToken) =>
        _changedFilesSince(plan, before, cancellationToken);

    // The files the step created in the project that its plan does not name, through the runner's reader.
    private string[] StrayFiles(PlanRecord plan, PlanStep step, int limit = 10) => _strayFiles(plan, step, limit);

    /// <summary>
    /// The rules a passing check still has to get through before the step is accepted: listed files left as they were, new
    /// files the plan does not name, the whole-project check and debugging output. Each may send the step back for one more
    /// round. ChargedSendBack: that round counts against the rung.
    /// </summary>
    internal async Task<(StepCompletion Result, bool ChargedSendBack)> ApplyAcceptanceRulesAsync(PlanRecord plan, PlanStep step, int attempt,
        string tier, PlanRunner.ModelAttemptResult model, int rung, int round, bool isFinalValidation, IReadOnlyList<string> changedFiles,
        FinalCheckFailure? finalCheckFailure, StepCompletion result, CancellationToken cancellationToken)
    {
        // A passing check does not finish a step that left a file it lists as it was: the worker gets one more round in this
        // conversation, once per attempt. If a listed file is still untouched after that round, the step is sent back too,
        // unless the round's report_blocker names the file (see UntouchedListedFilesAsync). It comes before the review, so a
        // step sent back for it is not reviewed first.
        // A step one of these rules sends back for its first (extra) round is not charged to the rung: the rounds the ladder counts
        // are for a check that fails, and a worker that passed its check should not lose a repair round to a rule's one message.
        bool chargedSendBack = false;
        StepEventScope at = PlanRunner.ScopeOf(plan, step, attempt, tier, model, rung, round);
        IReadOnlyList<string> untouched = result.Done
            ? await UntouchedListedFilesAsync(plan, step, isFinalValidation, cancellationToken)
            : [];
        // A worker told this many times that keeps passing its check is not sent round the ladder again: the step is taken
        // and the files it left are named, so a file that needed no change does not cost the whole ladder.
        if (untouched.Count > 0 && UntouchedSendBacksGiven(plan, step) >= _harness.UntouchedSendBacks &&
            NotNamedByBlocker(untouched, model.Blocker) is { Count: > 0 } leftAlone)
        {
            Record(at, UntouchedAcceptedKind,
                $"The check passed again and these listed files are still unchanged after {_harness.UntouchedSendBacks} send-backs: {string.Join(", ", leftAlone)}. The step is accepted with them named.");
            result = result with { Restored = PlanRunner.JoinNotes(result.Restored ?? string.Empty, $"Listed files left unchanged: {string.Join(", ", leftAlone)}.") };
        }
        else if (untouched.Count > 0 && !Written(plan, step, attempt, UntouchedRoundKind))
        {
            string note = UntouchedFilesMessage(untouched);
            Record(at, UntouchedRoundKind,
                $"The check passed, but these listed files were not changed: {string.Join(", ", untouched)}. The worker gets one more round before the step is accepted.");
            result = new StepCompletion(false, note, note, result.Restored);
        }
        else if (untouched.Count > 0 && NotNamedByBlocker(untouched, model.Blocker) is { Count: > 0 } stillUntouched)
        {
            string note = StillUntouchedMessage(stillUntouched);
            Record(at, UntouchedSentBackKind, $"Still unchanged after the extra round: {string.Join(", ", stillUntouched)}. The step is sent back.");
            chargedSendBack = true;
            result = new StepCompletion(false, note, note, result.Restored);
        }

        // Files the step left behind that the plan does not name get one extra round too, once per attempt (see
        // UnlistedNewFiles). A step the untouched rule just sent back is not given a second message in the same round.
        IReadOnlyList<string> unlisted = result.Done && !Written(plan, step, attempt, UnlistedRoundKind)
            ? UnlistedNewFiles(plan, step, isFinalValidation)
            : [];
        if (unlisted.Count > 0)
        {
            string note = UnlistedFilesMessage(unlisted);
            Record(at, UnlistedRoundKind,
                $"The check passed, but these files were created and are not part of this step: {UnlistedNames(unlisted)}. The worker gets one more round before the step is accepted.",
                unlisted);
            result = new StepCompletion(false, note, note, result.Restored);
        }

        // A passing step whose whole-project check failed gets one round too, once per attempt (see StepAcceptance.FinalCheck).
        // It comes before the review, so a step sent back for it is not reviewed first.
        if (finalCheckFailure is not null)
        {
            result = WithFinalCheckRound(plan, step, attempt, tier, model, rung, round, result, finalCheckFailure);
        }

        // Debugging output the step left in its changed files gets one more round too, once per attempt (see DebugOutputLinesAsync).
        // It comes after the rules above, so a step any of them sent back is looked at on its next passing check. Lines
        // still there after that round are named in the step-done note, which reads the completion's note.
        IReadOnlyList<DebugLine> debugLines = result.Done ? await DebugOutputLinesAsync(plan, step, attempt, changedFiles, cancellationToken) : [];
        if (debugLines.Count > 0 && !DebugRoundGiven(plan, step, attempt))
        {
            string note = DebugOutputMessage(debugLines);
            Record(at, DebugOutputRoundKind,
                $"The check passed, but these lines print debugging output: {DebugLocations(debugLines)}. The worker gets one more round before the step is accepted.");
            result = new StepCompletion(false, note, note, result.Restored);
        }
        else if (debugLines.Count > 0)
        {
            result = result with { Restored = PlanRunner.JoinNotes(result.Restored ?? string.Empty, $"Debug output still in: {DebugLocations(debugLines)}.") };
        }

        return (result, chargedSendBack);
    }
}
