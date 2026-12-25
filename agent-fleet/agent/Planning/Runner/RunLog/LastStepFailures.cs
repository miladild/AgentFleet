namespace AgentFleet;

/// <summary>
/// Reads what last went wrong with each unfinished step from the run log, which survives a restart. A step retried after its
/// plan blocked starts from this, instead of from nothing: the attempt count and the failure lived in the run that had ended.
/// </summary>
internal static class LastStepFailures
{
    /// <summary>
    /// The detail of the latest failure of each unfinished step, keyed by step id. Only check failures, final validation failures,
    /// model failures and timeouts count.
    /// </summary>
    public static Dictionary<int, string> Read(PlanRecord plan)
    {
        var failures = new Dictionary<int, string>();
        foreach (PlanRunEvent runEvent in plan.Events ?? [])
        {
            // What failed against tests that were wrong says nothing about the step's next start.
            if (runEvent is { Kind: RunEventKind.StepRetried, FailureClass: FleetPlanStore.TestsReopenedClass, StepId: { } reopened })
            {
                failures.Remove(reopened);
            }

            if (runEvent.StepId is { } stepId && !string.IsNullOrWhiteSpace(runEvent.Detail) &&
                runEvent.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed or RunEventKind.ModelFailed or RunEventKind.TimedOut &&
                plan.Steps.Any(step => step.Id == stepId && !step.IsDone))
            {
                failures[stepId] = runEvent.Detail;
            }
        }

        return failures;
    }
}
