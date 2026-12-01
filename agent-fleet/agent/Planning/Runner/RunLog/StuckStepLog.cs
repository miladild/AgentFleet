namespace AgentFleet;

/// <summary>
/// Passes each test-run result of a step attempt to the stuck-step guard, and writes the note or stop the guard gives into the
/// logger and the run log. The attempt's model calls and the step's checks both report through here, so the guard is asked and
/// its answer is written in one place. The guard is the one the runner holds, so a plan's streaks are forgotten with it.
/// </summary>
internal sealed class StuckStepLog(FleetPlanStore store, ILogger logger, StuckStepGuard guard)
{
    // Counts a test run's result for the step attempt and logs a note or a stop the stuck-step guard gives for it.
    public StuckDecision Observe(string planId, int stepId, int attempt, string tier, string? workspace, string? modelNode, int rung, int round,
        string family, OutcomeClass outcome, string? output, string source)
    {
        StuckDecision decision = guard.Observe(planId, stepId, attempt, family, outcome, output);
        if (decision.Action != StuckAction.None)
        {
            string what = decision.Action == StuckAction.Stop ? "stop" : "note";
            logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt}: {Outcome} {Repeats} times in a row ({Source}); the guard gives a {What}.",
                planId, stepId, attempt, OutcomeClassifier.Name(outcome), decision.Repeats, source, what);
            var at = new StepEventScope(planId, stepId, attempt, tier, modelNode, workspace, rung, round);
            store.AddEvent(at.PlanId, at.Event(RunEventKind.StuckGuard, $"{what} after {decision.Repeats} in a row ({source}): {decision.Note}")
                with { OutcomeClass = OutcomeClassifier.Name(outcome) });
        }

        return decision;
    }
}
