namespace AgentFleet;

/// <summary>What a submitted plan is reviewed, stored and recorded with.</summary>
internal sealed record PlanSubmitServices(
    FleetPlanStore PlanStore,
    PlanProposer Proposer,
    FleetConfigStore ConfigStore,
    FleetContextStore ContextStore,
    FleetContextJournal ContextJournal);
