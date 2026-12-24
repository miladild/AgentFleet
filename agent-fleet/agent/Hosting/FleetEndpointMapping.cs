using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>The HTTP endpoints of the fleet backend. Each group keeps the order the endpoints were always mapped in.</summary>
internal static class FleetEndpointMapping
{
    /// <summary>Maps the status endpoints.</summary>
    public static void MapFleetStatusEndpoints(this WebApplication app, StatusEndpointServices services) =>
        StatusEndpoints.Map(app, services);

    /// <summary>
    /// Maps the machines view (every machine with its graphics card, memory and installed models) and the routes that start a
    /// machine's engine from it.
    /// </summary>
    public static void MapFleetMachineEndpoints(this WebApplication app, MachineInventory inventory, MachineEngineServices engines)
    {
        MachineEndpoints.Map(app, inventory);
        MachineEngineEndpoints.Map(app, engines);
    }

    /// <summary>Maps the configuration endpoints.</summary>
    public static void MapFleetConfigEndpoints(this WebApplication app, ConfigEndpoints.Dependencies dependencies) =>
        ConfigEndpoints.Map(app, dependencies);

    /// <summary>Maps the plan endpoints.</summary>
    public static void MapFleetPlanEndpoints(this WebApplication app, PlanEndpointServices services) =>
        PlanEndpoints.Map(app, services);

    /// <summary>The endpoints the chat uses: approvals, sessions and tools.</summary>
    public static void MapFleetChatEndpoints(this WebApplication app, ChatEndpointServices services)
    {
        ApprovalEndpoints.Map(app, services.Approvals);
        SessionEndpoints.Map(app, services.ContextStore, services.PlanStore, services.ConfigStore);
        ToolEndpoints.Map(app, services.Tools.BuiltInTools, services.Tools.Sandbox, services.Tools.Registry, services.ConfigStore);
    }

    /// <summary>Maps the fit lab endpoints and the setup endpoints, in that order.</summary>
    public static void MapFleetLabAndSetupEndpoints(this WebApplication app, LabEndpointServices lab, SetupEndpointServices setup)
    {
        LabEndpoints.Map(app, lab.FitProbes, lab.WeeklyFitProbe, lab.PlanStore, lab.BenchResults);
        ModelLabEndpoints.Map(app, lab.ModelLab);
        ModelLabComparisonEndpoints.Map(app, lab.ModelLabComparisons, lab.ModelLabSource);
        ModelLabDatasetEndpoints.Map(app, lab.ModelLabDatasets);
        ModelLabTrainingEndpoints.Map(app, lab.ModelLabTraining);
        ModelLabAskEndpoints.Map(app, lab.ModelLabAsks);
        ModelLabRuntimeEndpoints.Map(app, lab.ModelLabRuntime);
        SetupEndpoints.Map(app, setup);
    }

    /// <summary>Maps the Ollama update endpoints and the sandbox endpoints.</summary>
    public static void MapFleetOllamaAndSandboxEndpoints(this WebApplication app, OllamaUpdateService ollamaUpdates,
        SandboxEndpointServices services)
    {
        OllamaUpdateEndpoints.Map(app, ollamaUpdates);
        SandboxEndpoints.Map(app, services.ConfigStore, services.Sandbox, services.SandboxLogger, services.Configuration);
    }

    /// <summary>Maps the AG-UI endpoint at the root path, which serves the agent to the web UI.</summary>
    public static void MapFleetAgentEndpoint(this WebApplication app, AIAgent agent) =>
        app.MapAGUIServer("/", agent);
}
