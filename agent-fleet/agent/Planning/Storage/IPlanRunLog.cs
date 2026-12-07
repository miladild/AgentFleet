namespace AgentFleet;

/// <summary>
/// The run log of a plan: what event writers need. It reads plans (the log lives in the plan) and appends events.
/// </summary>
internal interface IPlanRunLog : IPlanReader
{
    /// <summary>Appends a run-log event to a plan and returns the plan, or null when there is no such plan.</summary>
    PlanRecord? AddEvent(string id, PlanRunEvent entry);
}
