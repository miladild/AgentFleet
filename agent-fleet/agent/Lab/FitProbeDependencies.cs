namespace AgentFleet;

/// <summary>What the fit probes read from the fleet: its options, its plan store, its configuration and the HTTP client factory.</summary>
internal sealed record FitProbeDependencies(FleetOptions Options, FleetPlanStore Plans, FleetConfigStore Config, IHttpClientFactory Clients);
