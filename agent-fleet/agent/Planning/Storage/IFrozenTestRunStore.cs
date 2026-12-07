namespace AgentFleet;

/// <summary>The run store plus the frozen test store: what freezing and ruling on a step's tests needs.</summary>
internal interface IFrozenTestRunStore : IPlanRunStore, IFrozenTestStore
{
}
