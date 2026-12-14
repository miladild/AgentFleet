namespace AgentFleet;

/// <summary>What the lab endpoints read: the fit probes, the weekly fit measurement, the plans, the imported benchmark batches the model lab, and its training datasets.</summary>
internal sealed record LabEndpointServices(
    FitProbeService FitProbes,
    WeeklyFitProbeService WeeklyFitProbe,
    FleetPlanStore PlanStore,
    BenchResultStore BenchResults,
    ModelLabService ModelLab,
    ModelLabComparisonService ModelLabComparisons,
    ModelLabSource ModelLabSource,
    ModelLabDatasetService ModelLabDatasets);
