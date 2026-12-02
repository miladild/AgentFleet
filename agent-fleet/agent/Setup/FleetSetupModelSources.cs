namespace AgentFleet;

/// <summary>The stores and services the checklist's model-quality checks read. Each is null when the fleet runs without it.</summary>
internal sealed record FleetSetupModelSources(
    FleetPlanStore? PlanStore,
    FitProbeService? FitProbes,
    ModelRegressionNotifier? RegressionNotifier,
    WeeklyFitProbeService? WeeklyFitProbe);
