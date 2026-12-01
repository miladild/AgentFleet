namespace AgentFleet;

/// <summary>How a tool run ended: whether the runner killed it at its time limit, whether the stuck-step guard watched it, and what that guard decided.</summary>
internal sealed record CommandRunOutcome(bool Killed, bool WatchedForStuck, StuckDecision Stuck);
