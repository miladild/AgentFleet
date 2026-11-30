using System.Text.RegularExpressions;

namespace AgentFleet;

// What the runner writes down about checks, steps and finished runs.
internal sealed partial class PlanRunner
{
    /// <summary>The run-log kind written when a step's starting state is recorded for the first time.</summary>
    internal const string StepBaselineTakenEvent = "step-baseline-taken";

    /// <summary>The run-log kind written when a stored starting state was unusable and is recorded again; the detail gives the reason.</summary>
    internal const string StepBaselineRetakenEvent = "step-baseline-retaken";

    /// <summary>The run-log kind written when a step's starting state could not be saved to disk.</summary>
    internal const string StepBaselineUnsavedEvent = "step-baseline-unsaved";

    private void FinishInContext(string planId, string status, string note)
    {
        if (_services.Recorder is not null && ContextFor(planId) is { } contextId && _store.Get(planId) is { } plan)
        {
            _services.Recorder.PlanFinished(contextId, plan, status, note);
        }
    }

    private async Task RecordChangedFilesAsync(string planId)
    {
        try
        {
            PlanRecord? plan = _store.Get(planId);
            string? changed = await _tools.ChangedFilesAsync(plan?.WorkingDirectory, CancellationToken.None);
            if (changed is not null)
            {
                _store.AddEvent(planId, null, null, RunEventKind.FilesChanged,
                    detail: changed.Length == 0 ? "git reports no changed files." : changed);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not list the files changed by plan {PlanId}.", planId);
        }
    }

    // The outcome class of a check's run, by name, for the check's run-log event. A check that passed without reporting an exit code counts as exit 0.
    private static string CheckOutcomeName(StepCompletion result, bool timedOut) =>
        OutcomeClassifier.Name(CheckOutcomeClass(result, timedOut, textMayTellTimeLimit: false));

    // The class of a check's result. The stuck-step guard also reads the runner's own kill message in the text as a time limit
    // (a check on the hub comes back as that text); the run log's class stays as it was recorded before.
    private static OutcomeClass CheckOutcomeClass(StepCompletion result, bool timedOut, bool textMayTellTimeLimit)
    {
        int? exitCode = result.ExitCode;
        if (exitCode is null && result.Done)
        {
            exitCode = 0;
        }

        string output = result.Output ?? result.Message;
        return textMayTellTimeLimit
            ? OutcomeClassifier.OfRunnerResult(exitCode, timedOut, output)
            : OutcomeClassifier.Of(exitCode, timedOut, output);
    }

    // Counts a test run's result for the step attempt and logs a note or a stop the stuck-step guard gives for it.
    private StuckDecision ObserveStuck(string planId, int stepId, int attempt, string tier, string? workspace, string? modelNode, int rung, int round,
        string family, OutcomeClass outcome, string? output, string source)
    {
        StuckDecision decision = _stuckGuard.Observe(planId, stepId, attempt, family, outcome, output);
        if (decision.Action != StuckAction.None)
        {
            string what = decision.Action == StuckAction.Stop ? "stop" : "note";
            _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt}: {Outcome} {Repeats} times in a row ({Source}); the guard gives a {What}.",
                planId, stepId, attempt, OutcomeClassifier.Name(outcome), decision.Repeats, source, what);
            var at = new StepEventScope(planId, stepId, attempt, tier, modelNode, workspace, rung, round);
            _store.AddEvent(at.PlanId, at.Event(RunEventKind.StuckGuard, $"{what} after {decision.Repeats} in a row ({source}): {decision.Note}")
                with { OutcomeClass = OutcomeClassifier.Name(outcome) });
        }

        return decision;
    }

    private long? RecordCheck(PlanRecord plan, PlanStep step, int attempt, StepCompletion result, string? node) =>
        _services.Recorder is not null && ContextFor(plan.Id) is { } contextId
            ? _services.Recorder.CheckResult(contextId, plan, step, attempt, result.Done, result.Output ?? result.Message, node)
            : null;

    private void RecordStepDone(PlanRecord plan, PlanStep step, long? verificationEventId, string? node)
    {
        if (_services.Recorder is not null && ContextFor(plan.Id) is { } contextId)
        {
            _services.Recorder.StepDone(contextId, plan, step, verificationEventId, node);
        }
    }

    // The run-log scope of a step round, from the attempt's model result: its model node and the workspace's machine.
    internal static StepEventScope ScopeOf(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model, int rung, int round) =>
        ScopeFor(plan, step, attempt, tier, model.ModelNode, model.Machine, rung, round);

    // The run-log scope of a step round from its two nodes: the model's machine and the workspace's machine, either of which may be null.
    private static StepEventScope ScopeFor(PlanRecord plan, PlanStep step, int attempt, string tier, string? modelNode, string? workspaceNode,
        int rung, int round) =>
        new(plan.Id, step.Id, attempt, tier, modelNode, workspaceNode, rung, round);

    // Appends a run-log event for a step round. The node is the model's machine, else the workspace's.
    private void Record(StepEventScope at, string kind, string detail, IReadOnlyList<string>? changedFiles = null) =>
        _store.AddEvent(at.PlanId, at.Event(kind, detail) with { ChangedFiles = changedFiles });

    // Whether the one extra round of this kind already ran for the step in this attempt.
    private bool Written(PlanRecord plan, PlanStep step, int attempt, string kind) =>
        (_store.Get(plan.Id)?.Events ?? []).Any(runEvent =>
            runEvent.Kind == kind && runEvent.StepId == step.Id && runEvent.Attempt == attempt);

    // The model's closing sentence becomes the step's note. The router appends a "via <node>"
    // footer to every answer; that is not part of what was done.
    internal static string Summarize(string text)
    {
        string cleaned = ViaFooter().Replace(text ?? string.Empty, string.Empty).Trim();
        string oneLine = string.Join(' ', cleaned.Split(LineBreaks, StringSplitOptions.RemoveEmptyEntries)).Trim();
        return oneLine.Length <= 300 ? oneLine : oneLine[..300].TrimEnd() + "...";
    }

    // The machine that answered, from the router's "via <node>" footer.
    internal static string? ViaNode(string? text)
    {
        Match match = ViaFooter().Match(text ?? string.Empty);
        return match.Success ? match.Groups["node"].Value : null;
    }

    [GeneratedRegex(@"\s*_?[—-]\s*via (?<node>[a-z0-9-]+)_?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ViaFooter();
}
