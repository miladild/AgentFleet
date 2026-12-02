namespace AgentFleet;

/// <summary>The machine a model client serves, the health monitor that tracks it and the log its client writes to.</summary>
internal sealed record FleetNodeContext(FleetNodeDefinition Node, FleetHealthMonitor HealthMonitor, ILogger Logger);
