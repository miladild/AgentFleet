namespace AgentFleet;

/// <summary>The run store plus the runner's own automatic retry of a step, used when a step is about to be parked.</summary>
internal interface IStepRetryStore : IPlanRunStore
{
    /// <summary>Gives a step the runner's own fresh start, noted in the log as automatic, and returns the plan, or null when there is none.</summary>
    PlanRecord? RetryStepAutomatically(string id, int stepId, string detail);

    /// <summary>Puts a step that would be parked back in the queue for the hub's one last try, and logs why.</summary>
    PlanRecord? StartHubLastTry(string id, int stepId, string hub, string detail);
}
