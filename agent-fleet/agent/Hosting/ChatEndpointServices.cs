namespace AgentFleet;

/// <summary>What the chat endpoints read: the approvals waiting for the user, the sessions and plans, the config and the tools.</summary>
internal sealed record ChatEndpointServices(
    ChatApprovals Approvals,
    FleetContextStore ContextStore,
    FleetPlanStore PlanStore,
    FleetConfigStore ConfigStore,
    ConfigEndpoints.ToolSurface Tools);
