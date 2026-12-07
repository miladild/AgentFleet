namespace AgentFleet;

/// <summary>
/// Read-only access to stored plans. Classes that only look a plan up (to read its steps, settings or run log) take this
/// instead of the whole plan store, so they cannot reach its writers.
/// </summary>
internal interface IPlanReader
{
    /// <summary>Returns the plan with this id, or null when there is no such plan.</summary>
    PlanRecord? Get(string id);

    /// <summary>Returns the run-log events of one step since its last retry (empty when the plan is unknown).</summary>
    PlanRunEvent[] StepEventsSinceRetry(string planId, int stepId);
}
