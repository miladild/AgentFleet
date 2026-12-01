namespace AgentFleet;

/// <summary>The services every router is built with: health, modes, plan state, the read-only tool set and the activity log.</summary>
internal sealed record FleetRouterDependencies(
    FleetHealthMonitor HealthMonitor,
    FleetModeService ModeService,
    FleetPlanModeService PlanModeService,
    FleetPlanStore PlanStore,
    SwappableNameSet ReadOnlyTools,
    FleetActivityLog ActivityLog);
