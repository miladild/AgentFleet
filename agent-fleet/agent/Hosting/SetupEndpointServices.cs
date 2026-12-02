namespace AgentFleet;

/// <summary>What the setup checklist endpoints read and start: the setup checks, model downloads, the tool registry, machine health and the options.</summary>
internal sealed record SetupEndpointServices(
    FleetSetupService SetupService,
    ModelPullService ModelPulls,
    FleetToolRegistry ToolRegistry,
    FleetHealthMonitor HealthMonitor,
    FleetOptions Options);
