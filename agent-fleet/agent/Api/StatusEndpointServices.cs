namespace AgentFleet;

/// <summary>What the health, mode, status and activity endpoints read from.</summary>
internal sealed record StatusEndpointServices(
    FleetHealthMonitor HealthMonitor,
    FleetOptions Options,
    FleetModeService ModeService,
    FleetPlanModeService PlanModeService,
    FleetActivityLog ActivityLog,
    EngineControl Engines);
