using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>The HTTP endpoints of the fleet backend. Each group keeps the order the endpoints were always mapped in.</summary>
internal static class FleetEndpointMapping
{
    public static void MapFleetStatusEndpoints(this WebApplication app, StatusEndpointServices services) =>
        StatusEndpoints.Map(app, services);

    public static void MapFleetConfigEndpoints(this WebApplication app, ConfigEndpoints.Dependencies dependencies) =>
        ConfigEndpoints.Map(app, dependencies);

    public static void MapFleetPlanEndpoints(this WebApplication app, PlanEndpointServices services) =>
        PlanEndpoints.Map(app, services);

    /// <summary>The endpoints the chat uses: approvals, sessions and tools.</summary>
    public static void MapFleetChatEndpoints(this WebApplication app, ChatEndpointServices services)
    {
        ApprovalEndpoints.Map(app, services.Approvals);
        SessionEndpoints.Map(app, services.ContextStore, services.PlanStore, services.ConfigStore);
        ToolEndpoints.Map(app, services.Tools.BuiltInTools, services.Tools.Sandbox, services.Tools.Registry, services.ConfigStore);
    }

    public static void MapFleetLabAndSetupEndpoints(this WebApplication app, LabEndpointServices lab, SetupEndpointServices setup)
    {
        LabEndpoints.Map(app, lab.FitProbes, lab.WeeklyFitProbe, lab.PlanStore, lab.BenchResults);
        SetupEndpoints.Map(app, setup);
    }

    public static void MapFleetOllamaAndSandboxEndpoints(this WebApplication app, OllamaUpdateService ollamaUpdates,
        SandboxEndpointServices services)
    {
        OllamaUpdateEndpoints.Map(app, ollamaUpdates);
        SandboxEndpoints.Map(app, services.ConfigStore, services.Sandbox, services.SandboxLogger, services.Configuration);
    }

    public static void MapFleetAgentEndpoint(this WebApplication app, AIAgent agent) =>
        app.MapAGUIServer("/", agent);
}
