namespace AgentFleet;

/// <summary>The services the agent pipeline is built from: the tool registry, the context journal, plan mode and the function invoker.</summary>
internal sealed record FleetAgentServices(
    FleetToolRegistry ToolRegistry,
    FleetContextJournal Journal,
    FleetPlanModeService PlanModeService,
    FleetFunctionInvoker Invoker);
