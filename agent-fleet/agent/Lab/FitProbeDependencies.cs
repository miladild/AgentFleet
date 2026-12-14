namespace AgentFleet;

/// <summary>
/// What the fit probes read from the fleet: its options, its plan store, its configuration and the HTTP client factory, and
/// the gate that knows the other long jobs (without one, as in a test that builds the service alone, none is checked).
/// </summary>
internal sealed record FitProbeDependencies(FleetOptions Options, FleetPlanStore Plans, FleetConfigStore Config, IHttpClientFactory Clients,
    LabJobGate? LongJobs = null);
