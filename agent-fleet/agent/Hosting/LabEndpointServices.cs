namespace AgentFleet;

/// <summary>What the lab endpoints read: the fit probes, the weekly fit measurement, the plans and the imported benchmark batches.</summary>
internal sealed record LabEndpointServices(
    FitProbeService FitProbes,
    WeeklyFitProbeService WeeklyFitProbe,
    FleetPlanStore PlanStore,
    BenchResultStore BenchResults);
