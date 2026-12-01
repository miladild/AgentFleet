using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>The HTTP endpoints of the fleet backend. Each group keeps the order the endpoints were always mapped in.</summary>
internal static class FleetEndpointMapping
{
    public static void MapFleetStatusEndpoints(this WebApplication app, FleetHealthMonitor healthMonitor, FleetOptions fleetOptions,
        FleetModeService modeService, FleetPlanModeService planModeService, FleetActivityLog activityLog) =>
        StatusEndpoints.Map(app, healthMonitor, fleetOptions, modeService, planModeService, activityLog);

    public static void MapFleetConfigEndpoints(this WebApplication app, FleetConfigStore fleetConfigStore, FleetOptions fleetOptions,
        int defaultContextLength, FleetToolRegistry toolRegistry, Dictionary<string, string> toolDescriptions,
        (string Name, AITool Tool)[] builtInTools, SandboxHolder sandbox, ReloadableRouter router, ILoggerFactory loggerFactory) =>
        ConfigEndpoints.Map(app, new ConfigEndpoints.Dependencies(fleetConfigStore, fleetOptions, defaultContextLength,
            new ConfigEndpoints.ToolSurface(toolRegistry, toolDescriptions, builtInTools, sandbox), router, loggerFactory));

    public static void MapFleetPlanEndpoints(this WebApplication app, FleetPlanStore planStore, PlanRunner planRunner, PlanTools planTools,
        FleetOptions fleetOptions, FleetConfigStore fleetConfigStore, FleetContextStore contextStore, FleetContextJournal contextJournal) =>
        PlanEndpoints.Map(app, planStore, planRunner, planTools, fleetOptions, fleetConfigStore, contextStore, contextJournal);

    /// <summary>The endpoints the chat uses: approvals, sessions and tools.</summary>
    public static void MapFleetChatEndpoints(this WebApplication app, ChatApprovals chatApprovals, FleetContextStore contextStore,
        FleetPlanStore planStore, FleetConfigStore fleetConfigStore, (string Name, AITool Tool)[] builtInTools, SandboxHolder sandbox,
        FleetToolRegistry toolRegistry)
    {
        ApprovalEndpoints.Map(app, chatApprovals);
        SessionEndpoints.Map(app, contextStore, planStore, fleetConfigStore);
        ToolEndpoints.Map(app, builtInTools, sandbox, toolRegistry, fleetConfigStore);
    }

    public static void MapFleetLabAndSetupEndpoints(this WebApplication app, FitProbeService fitProbeService,
        WeeklyFitProbeService weeklyFitProbe, FleetPlanStore planStore, BenchResultStore benchResults, FleetSetupService setupService,
        ModelPullService modelPulls, FleetToolRegistry toolRegistry, FleetHealthMonitor healthMonitor, FleetOptions fleetOptions)
    {
        LabEndpoints.Map(app, fitProbeService, weeklyFitProbe, planStore, benchResults);
        SetupEndpoints.Map(app, setupService, modelPulls, toolRegistry, healthMonitor, fleetOptions);
    }

    public static void MapFleetOllamaAndSandboxEndpoints(this WebApplication app, OllamaUpdateService ollamaUpdates,
        FleetConfigStore fleetConfigStore, SandboxHolder sandbox, Microsoft.Extensions.Logging.ILogger sandboxLogger, IConfiguration configuration)
    {
        OllamaUpdateEndpoints.Map(app, ollamaUpdates);
        SandboxEndpoints.Map(app, fleetConfigStore, sandbox, sandboxLogger, configuration);
    }

    public static void MapFleetAgentEndpoint(this WebApplication app, AIAgent agent) =>
        app.MapAGUIServer("/", agent);
}
