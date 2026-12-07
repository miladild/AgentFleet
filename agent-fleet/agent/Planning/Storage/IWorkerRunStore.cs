namespace AgentFleet;

/// <summary>
/// A plan store seen by the classes that run a step on a worker machine: the run log and plan updates plus the worker baselines.
/// </summary>
internal interface IWorkerRunStore : IPlanRunStore, IWorkerBaselineStore
{
}
