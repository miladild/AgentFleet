using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>The configuration: reading it, saving it, and the checks the Config panel makes before saving.</summary>
internal static partial class ConfigEndpoints
{
    /// <summary>The tool side of the config: the registry, the built-in tools with their descriptions, and the sandbox that gates one of them.</summary>
    internal sealed record ToolSurface(FleetToolRegistry Registry, IReadOnlyDictionary<string, string> Descriptions,
        (string Name, AITool Tool)[] BuiltInTools, SandboxHolder Sandbox);

    /// <summary>
    /// What the configuration endpoints are built from, handed in once by the host. Engines turns off the engines a machine switch
    /// left unused; without it a save turns nothing off.
    /// </summary>
    internal sealed record Dependencies(FleetConfigSource Source, ToolSurface Tools, ReloadableRouter Router, ILoggerFactory LoggerFactory,
        EngineTurnOff? Engines = null);

    /// <summary>Maps the configuration routes: the reads, the checks made before saving, and the save routes.</summary>
    public static void Map(WebApplication app, Dependencies dependencies)
    {
        MapReadRoutes(app, dependencies);
        MapCheckRoutes(app, dependencies.Source.Options, dependencies.LoggerFactory);
        MapSaveRoutes(app, dependencies);
    }

    // The reads: the whole config for the panel, and the narrow tool list the VS Code extension uses.
    private static void MapReadRoutes(WebApplication app, Dependencies dependencies)
    {
        MapFleetConfigRoute(app, dependencies);
        MapFleetToolsRoute(app, dependencies.Source.Store, dependencies.Tools.Registry);
    }

    private static void MapFleetConfigRoute(WebApplication app, Dependencies dependencies)
    {
        var group = app.MapGroup("/api/fleet-config");
        FleetConfigStore fleetConfigStore = dependencies.Source.Store;
        int defaultContextLength = dependencies.Source.DefaultContextLength;
        ToolSurface surface = dependencies.Tools;
        FleetToolRegistry toolRegistry = surface.Registry;

        group.MapGet("", () =>
        {
            FleetConfig config = fleetConfigStore.Current;
            LimitsPayload limits = LimitsPayloadOf(config, dependencies.Source.Environment);
            return Results.Json(new
            {
                version = fleetConfigStore.Version,
                defaultContextLength,
                triageModel = config.TriageModel,
                nodes = NodesPayload(config.Nodes),
                tools = ToolsPayload(config, surface),
                mcpServers = config.McpServerMap,
                // What actually happened at the last startup, which can differ from the saved
                // config (edited since, or a server that failed to start).
                mcpStatus = toolRegistry.Mcp.Statuses,
                history = new { deleteAfterDays = config.History?.DeleteAfterDays ?? 0 },
                customTools = config.CustomToolMap,
                chatApprovals = config.ChatApprovalSettings,
                weeklyProbe = config.WeeklyProbeSettings,
                plan = config.Plan,
                testWriter = TestWriterPayloadOf(config),
                limits = limits.Limits,
                limitsInEffect = limits.InEffect,
                limitRanges = limits.Ranges,
                customStatus = toolRegistry.CustomStatuses
            });
        });
    }

    // VS Code's extension uses this narrow projection to avoid offering the same MCP
    // server tool twice when a server is configured both here and in VS Code. Do not
    // expose the full fleet config (which can contain server headers and URLs).
    private static void MapFleetToolsRoute(WebApplication app, FleetConfigStore fleetConfigStore, FleetToolRegistry toolRegistry)
    {
        var group = app.MapGroup("/api/fleet-tools");
        group.MapGet("", () =>
        {
            FleetConfig config = fleetConfigStore.Current;
            return Results.Json(new
            {
                tools = toolRegistry.Mcp.Tools
                    .Where(entry => config.IsToolEnabled(entry.Tool.Name))
                    .Select(entry => new
                    {
                        name = entry.Tool.Name,
                        source = entry.Server,
                        description = entry.Tool.Description ?? string.Empty,
                        inputSchema = entry.Tool.ProtocolTool.InputSchema
                    })
            });
        });
    }

    private static IEnumerable<object> NodesPayload(IEnumerable<FleetNodeConfig> nodes) =>
        nodes.Select(node => (object)new { node.Name, node.Url, node.Model, node.Purpose, node.Tier, node.Vision, node.Fallback, node.ContextLength, node.Api, node.Caveman, node.Ponytail, node.Workspace, node.Thinking, node.VisionMode, node.OllamaUpdate, node.AttemptMinutes });

    // Everything the Config panel can list: each tool's description, parameters and where it comes from.
    // Built from the code's own tool list, not just the persisted file, so a tool added after
    // the config file was first written still shows up (IsToolEnabled defaults it to on).
    private static object ToolsPayload(FleetConfig config, ToolSurface surface)
    {
        FleetToolRegistry toolRegistry = surface.Registry;
        IReadOnlyDictionary<string, string> toolDescriptions = surface.Descriptions;
        (string Name, AITool Tool)[] builtInTools = surface.BuiltInTools;
        SandboxHolder sandbox = surface.Sandbox;
        return toolDescriptions
            .Where(pair => pair.Key != "run_sandboxed_code" || sandbox.Executor is not null)
            .Select(pair => (Name: pair.Key, Description: pair.Value, Source: "built-in", Tool: (AITool?)builtInTools.FirstOrDefault(tool => tool.Name == pair.Key).Tool))
            .Concat(toolRegistry.Mcp.Tools.Select(entry => (
                Name: entry.Tool.Name,
                Description: entry.Tool.Description ?? string.Empty,
                Source: entry.Server,
                Tool: (AITool?)entry.Tool)))
            .Where(entry => !config.CustomToolMap.ContainsKey(entry.Name))
            .ToDictionary(
                entry => entry.Name,
                entry => new
                {
                    enabled = config.IsToolEnabled(entry.Name),
                    description = entry.Description,
                    source = entry.Source,
                    parameters = ParametersOf(entry.Tool)
                },
                StringComparer.Ordinal);
    }

    // A tool's parameters as the Config panel's "Try it" form needs them, read from the schema the model sees.
    private static IReadOnlyList<object> ParametersOf(AITool? tool)
    {
        if (tool is not AIFunction function || function.JsonSchema.ValueKind != System.Text.Json.JsonValueKind.Object ||
            !function.JsonSchema.TryGetProperty("properties", out System.Text.Json.JsonElement properties) ||
            properties.ValueKind != System.Text.Json.JsonValueKind.Object)
        {
            return [];
        }

        HashSet<string> required = function.JsonSchema.TryGetProperty("required", out System.Text.Json.JsonElement names) && names.ValueKind == System.Text.Json.JsonValueKind.Array
            ? names.EnumerateArray().Select(name => name.GetString() ?? string.Empty).ToHashSet(StringComparer.Ordinal)
            : [];
        return [.. properties.EnumerateObject().Select(property => (object)new
        {
            name = property.Name,
            type = property.Value.TryGetProperty("type", out System.Text.Json.JsonElement type)
                ? (type.ValueKind == System.Text.Json.JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()).FirstOrDefault(t => t != "null") : type.GetString()) ?? "string"
                : "string",
            description = property.Value.TryGetProperty("description", out System.Text.Json.JsonElement description) ? description.GetString() : null,
            required = required.Contains(property.Name)
        })];
    }
}
