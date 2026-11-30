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

    // The morning question is "what did it change?". When the project is a git repository, the run
    // log ends with git's own list of changed files. Best effort: never lets a failure here hide how
    // the run ended.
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
        _contexts.CheckResult(plan, step, attempt, result, node);

    private void RecordStepDone(PlanRecord plan, PlanStep step, long? verificationEventId, string? node) =>
        _contexts.StepDone(plan, step, verificationEventId, node);
}
