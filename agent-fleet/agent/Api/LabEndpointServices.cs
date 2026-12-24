namespace AgentFleet;

/// <summary>What the lab endpoints read: the fit probes, the weekly fit measurement, the plans, the imported benchmark batches, and the model lab with its datasets and training jobs.</summary>
internal sealed record LabEndpointServices(
    FitProbeService FitProbes,
    WeeklyFitProbeService WeeklyFitProbe,
    FleetPlanStore PlanStore,
    BenchResultStore BenchResults,
    ModelLabService ModelLab,
    ModelLabComparisonService ModelLabComparisons,
    ModelLabSource ModelLabSource,
    ModelLabDatasetService ModelLabDatasets,
    ModelLabTrainingService ModelLabTraining,
    ModelLabAskService ModelLabAsks,
    ModelLabRuntimeUpdateService ModelLabRuntime);
