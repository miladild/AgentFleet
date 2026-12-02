namespace AgentFleet;

/// <summary>What the plan endpoints read, run and submit plans to.</summary>
internal sealed record PlanEndpointServices(
    FleetPlanStore PlanStore,
    PlanRunner PlanRunner,
    FleetOptions Options,
    PlanSubmitServices Submission);
