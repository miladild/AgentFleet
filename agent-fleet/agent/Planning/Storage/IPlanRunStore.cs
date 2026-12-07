namespace AgentFleet;

/// <summary>
/// Reading, logging to and changing a plan: what the runner's step and run handling needs, without the plan store's
/// creation, approval, export and scheduling members.
/// </summary>
internal interface IPlanRunStore : IPlanRunLog
{
    /// <summary>Applies a change to a stored plan under the store's lock and returns the result, or null when there is no such plan.</summary>
    PlanRecord? Update(string id, Func<PlanRecord, PlanRecord> change);
}
