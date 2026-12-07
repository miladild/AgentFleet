namespace AgentFleet;

/// <summary>The run store plus the step round queries: what the group runner's judging needs.</summary>
internal interface IStepRoundRunStore : IPlanRunStore, IStepRoundQueries
{
}
