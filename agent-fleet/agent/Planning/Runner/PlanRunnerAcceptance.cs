namespace AgentFleet;

// What a passing check still has to get through before its step is done.
internal sealed partial class PlanRunner
{
    /// <summary>
    /// The rules a passing check still has to get through before the step is accepted: listed files left as they were, new
    /// files the plan does not name, the whole-project check and debugging output. Each may send the step back for one more
    /// round. ChargedSendBack: that round counts against the rung.
    /// </summary>
    private async Task<(StepCompletion Result, bool ChargedSendBack)> ApplyAcceptanceRulesAsync(PlanRecord plan, PlanStep step, int attempt,
        string tier, ModelAttemptResult model, int rung, int round, bool isFinalValidation, IReadOnlyList<string> changedFiles,
        FinalCheckFailure? finalCheckFailure, StepCompletion result, CancellationToken cancellationToken)
    {
        // A passing check does not finish a step that left a file it lists as it was: the worker gets one more round in this
        // conversation, once per attempt. If a listed file is still untouched after that round, the step is sent back too,
        // unless the round's report_blocker names the file (see UntouchedListedFilesAsync). It comes before the review, so a
        // step sent back for it is not reviewed first.
        // A step one of these rules sends back for its first (extra) round is not charged to the rung: the rounds the ladder counts
        // are for a check that fails, and a worker that passed its check should not lose a repair round to a rule's one message.
        bool chargedSendBack = false;
        IReadOnlyList<string> untouched = result.Done
            ? await UntouchedListedFilesAsync(plan, step, isFinalValidation, cancellationToken)
            : [];
        // A worker told this many times that keeps passing its check is not sent round the ladder again: the step is taken
        // and the files it left are named, so a file that needed no change does not cost the whole ladder.
        if (untouched.Count > 0 && UntouchedSendBacksGiven(plan, step) >= _harness.UntouchedSendBacks &&
            NotNamedByBlocker(untouched, model.Blocker) is { Count: > 0 } leftAlone)
        {
            _store.AddEvent(plan.Id, step.Id, attempt, UntouchedAcceptedKind, tier, node: model.ModelNode ?? model.Machine,
                detail: $"The check passed again and these listed files are still unchanged after {_harness.UntouchedSendBacks} send-backs: {string.Join(", ", leftAlone)}. The step is accepted with them named.",
                modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
            result = result with { Restored = JoinNotes(result.Restored ?? string.Empty, $"Listed files left unchanged: {string.Join(", ", leftAlone)}.") };
        }
        else if (untouched.Count > 0 && !UntouchedRoundGiven(plan, step, attempt))
        {
            string note = UntouchedFilesMessage(untouched);
            _store.AddEvent(plan.Id, step.Id, attempt, UntouchedRoundKind, tier, node: model.ModelNode ?? model.Machine,
                detail: $"The check passed, but these listed files were not changed: {string.Join(", ", untouched)}. The worker gets one more round before the step is accepted.",
                modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
            result = new StepCompletion(false, note, note, result.Restored);
        }
        else if (untouched.Count > 0 && NotNamedByBlocker(untouched, model.Blocker) is { Count: > 0 } stillUntouched)
        {
            string note = StillUntouchedMessage(stillUntouched);
            _store.AddEvent(plan.Id, step.Id, attempt, UntouchedSentBackKind, tier, node: model.ModelNode ?? model.Machine,
                detail: $"Still unchanged after the extra round: {string.Join(", ", stillUntouched)}. The step is sent back.",
                modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
            chargedSendBack = true;
            result = new StepCompletion(false, note, note, result.Restored);
        }

        // Files the step left behind that the plan does not name get one extra round too, once per attempt (see
        // UnlistedNewFiles). A step the untouched rule just sent back is not given a second message in the same round.
        IReadOnlyList<string> unlisted = result.Done && !UnlistedRoundGiven(plan, step, attempt)
            ? UnlistedNewFiles(plan, step, isFinalValidation)
            : [];
        if (unlisted.Count > 0)
        {
            string note = UnlistedFilesMessage(unlisted);
            _store.AddEvent(plan.Id, step.Id, attempt, UnlistedRoundKind, tier, node: model.ModelNode ?? model.Machine,
                detail: $"The check passed, but these files were created and are not part of this step: {UnlistedNames(unlisted)}. The worker gets one more round before the step is accepted.",
                modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round, changedFiles: unlisted);
            result = new StepCompletion(false, note, note, result.Restored);
        }

        // A passing step whose whole-project check failed gets one round too, once per attempt (see PlanRunnerRegression).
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
            _store.AddEvent(plan.Id, step.Id, attempt, DebugOutputRoundKind, tier, node: model.ModelNode ?? model.Machine,
                detail: $"The check passed, but these lines print debugging output: {DebugLocations(debugLines)}. The worker gets one more round before the step is accepted.",
                modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
            result = new StepCompletion(false, note, note, result.Restored);
        }
        else if (debugLines.Count > 0)
        {
            result = result with { Restored = JoinNotes(result.Restored ?? string.Empty, $"Debug output still in: {DebugLocations(debugLines)}.") };
        }

        return (result, chargedSendBack);
    }
}
