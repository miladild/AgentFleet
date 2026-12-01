using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>The configuration: reading it, saving it, and the checks the Config panel makes before saving.</summary>
internal static class ConfigEndpoints
{
    public static void Map(WebApplication app, FleetConfigStore fleetConfigStore, FleetOptions fleetOptions, int defaultContextLength,
        FleetToolRegistry toolRegistry, IReadOnlyDictionary<string, string> toolDescriptions, (string Name, AITool Tool)[] builtInTools,
        SandboxHolder sandbox, ReloadableRouter router, ILoggerFactory loggerFactory)
    {
        MapReadRoutes(app, fleetConfigStore, defaultContextLength, toolRegistry, toolDescriptions, builtInTools, sandbox);
        MapCheckRoutes(app, fleetOptions, loggerFactory);
        MapSaveRoutes(app, fleetConfigStore, defaultContextLength, toolRegistry, toolDescriptions, builtInTools, sandbox, router, loggerFactory);
    }

    // The reads: the whole config for the panel, and the narrow tool list the VS Code extension uses.
    private static void MapReadRoutes(WebApplication app, FleetConfigStore fleetConfigStore, int defaultContextLength,
        FleetToolRegistry toolRegistry, IReadOnlyDictionary<string, string> toolDescriptions, (string Name, AITool Tool)[] builtInTools,
        SandboxHolder sandbox)
    {
        app.MapGet("/api/fleet-config", () =>
        {
            FleetConfig config = fleetConfigStore.Current;
            return Results.Json(new
            {
                version = fleetConfigStore.Version,
                defaultContextLength,
                triageModel = config.TriageModel,
                nodes = config.Nodes.Select(node => new { node.Name, node.Url, node.Model, node.Purpose, node.Tier, node.Vision, node.Fallback, node.ContextLength, node.Api, node.Caveman, node.Ponytail, node.Workspace, node.Thinking, node.VisionMode, node.OllamaUpdate }),
                tools = ToolsPayload(config, toolRegistry, toolDescriptions, builtInTools, sandbox),
                mcpServers = config.McpServerMap,
                // What actually happened at the last startup, which can differ from the saved
                // config (edited since, or a server that failed to start).
                mcpStatus = toolRegistry.Mcp.Statuses,
                history = new { deleteAfterDays = config.History?.DeleteAfterDays ?? 0 },
                customTools = config.CustomToolMap,
                chatApprovals = config.ChatApprovalSettings,
                weeklyProbe = config.WeeklyProbeSettings,
                plan = config.Plan,
                customStatus = toolRegistry.CustomStatuses
            });
        });

        // VS Code's extension uses this narrow projection to avoid offering the same MCP
        // server tool twice when a server is configured both here and in VS Code. Do not
        // expose the full fleet config (which can contain server headers and URLs).
        app.MapGet("/api/fleet-tools", () =>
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

    // The checks the Config panel makes before anything is saved: a server's tools, and the models a machine offers.
    private static void MapCheckRoutes(WebApplication app, FleetOptions fleetOptions, ILoggerFactory loggerFactory)
    {
        MapMcpTestRoute(app, loggerFactory);
        MapModelListRoute(app, fleetOptions);
    }

    // Starts a server once and lists its tools, so the Config panel can check an entry before it is saved.
    // It runs the given command on this machine, which the tools already allow; RequestGuard keeps browsers
    // on other sites out.
    private static void MapMcpTestRoute(WebApplication app, ILoggerFactory loggerFactory)
    {
        app.MapPost("/api/mcp/test", async (McpTestRequest request, CancellationToken cancellationToken) =>
        {
            string name = string.IsNullOrWhiteSpace(request.Name) ? "test" : request.Name.Trim();
            FleetMcpServerConfig server = request.Server with { Type = (request.Server.Type ?? string.Empty).Trim().ToLowerInvariant() };
            string? problem = McpServerProblem(server);
            if (problem is not null)
            {
                return Results.BadRequest(new { error = problem });
            }

            McpTestResult result = await McpToolProvider.TestAsync(name, server, loggerFactory, cancellationToken);
            return Results.Json(result);
        });
    }

    private static string? McpServerProblem(FleetMcpServerConfig server) => server.Type switch
    {
        "stdio" when string.IsNullOrWhiteSpace(server.Command) => "A stdio server needs a command.",
        "http" when string.IsNullOrWhiteSpace(server.Url) => "An http server needs a URL.",
        "stdio" or "http" => null,
        _ => "Type must be stdio or http."
    };

    private static void MapModelListRoute(WebApplication app, FleetOptions fleetOptions)
    {
        app.MapGet("/api/fleet-config/models", async (string url, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken) =>
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? endpoint) || endpoint.Scheme is not ("http" or "https"))
            {
                return Results.BadRequest(new { error = "url must be an absolute http(s) URL." });
            }

            if (NodeVisionMode.IsTurnedOffAt(fleetOptions.Nodes, endpoint))
            {
                return Results.BadRequest(new { error = NodeVisionMode.TurnedOffRefusal });
            }

            return await InstalledModelsResultAsync(endpoint, httpClientFactory, cancellationToken);
        });
    }

    /// <summary>The models a machine's Ollama lists at its tags address, sorted by name; a 502 when it cannot be read.</summary>
    private static async Task<IResult> InstalledModelsResultAsync(Uri endpoint, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken)
    {
        Uri tagsEndpoint = new UriBuilder(
            endpoint.Scheme,
            endpoint.Host,
            endpoint.IsDefaultPort ? -1 : endpoint.Port,
            "api/tags").Uri;

        using CancellationTokenSource timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(TimeSpan.FromSeconds(5));

        try
        {
            HttpClient client = httpClientFactory.CreateClient(FleetHealthMonitor.HttpClientName);
            using HttpResponseMessage response = await client.GetAsync(tagsEndpoint, timeoutSource.Token);
            if (!response.IsSuccessStatusCode)
            {
                return Results.Json(
                    new { error = $"HTTP {(int)response.StatusCode} from {tagsEndpoint}" },
                    statusCode: StatusCodes.Status502BadGateway);
            }

            OllamaModelsResponse? tags = await response.Content.ReadFromJsonAsync<OllamaModelsResponse>(timeoutSource.Token);
            return Results.Json(new
            {
                models = (tags?.Models ?? [])
                    .Where(model => model.Name is not null)
                    .Select(model => new { name = model.Name, sizeBytes = model.Size })
                    .OrderBy(model => model.name, StringComparer.Ordinal)
            });
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return Results.Json(
                new { error = $"Could not reach {tagsEndpoint}: {exception.Message}" },
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    // Saving the whole config, and changing one node's context length in place.
    private static void MapSaveRoutes(WebApplication app, FleetConfigStore fleetConfigStore, int defaultContextLength,
        FleetToolRegistry toolRegistry, IReadOnlyDictionary<string, string> toolDescriptions, (string Name, AITool Tool)[] builtInTools,
        SandboxHolder sandbox, ReloadableRouter router, ILoggerFactory loggerFactory)
    {
        MapSaveConfigRoute(app, fleetConfigStore, defaultContextLength, toolRegistry, toolDescriptions, builtInTools, sandbox, router, loggerFactory);
        MapNodeContextRoute(app, fleetConfigStore, router);
    }

    // Saves the whole config from the Config panel and applies it: tools and MCP servers first, then machines and the triage model.
    private static void MapSaveConfigRoute(WebApplication app, FleetConfigStore fleetConfigStore, int defaultContextLength,
        FleetToolRegistry toolRegistry, IReadOnlyDictionary<string, string> toolDescriptions, (string Name, AITool Tool)[] builtInTools,
        SandboxHolder sandbox, ReloadableRouter router, ILoggerFactory loggerFactory)
    {
        app.MapPut("/api/fleet-config", async (FleetConfigUpdateRequest request, CancellationToken cancellationToken) =>
        {
            try
            {
                FleetConfig current = fleetConfigStore.Current;
                Dictionary<string, FleetToolConfig>? updatedTools = FleetConfigStore.MergeToolSwitches(current.Tools, request.Tools);

                FleetConfig updated = BuildUpdatedConfig(request, current, updatedTools);

                if (updated.CustomToolMap.Keys.FirstOrDefault(name => toolDescriptions.ContainsKey(name) || name == PlanGate.BlockedToolName) is { } clash)
                {
                    return Results.BadRequest(new { error = $"{clash} is the name of a built-in tool. Give your tool another name." });
                }

                if (!fleetConfigStore.TrySave(updated, request.IfVersion, out FleetConfig saved, out string version))
                {
                    return FleetConfigResponses.VersionConflict(version);
                }

                // Everything here applies now: tools and MCP servers through the tool registry, machines and the
                // triage model by building a new router and swapping it in.
                await toolRegistry.ReloadAsync(cancellationToken);
                bool machinesChanged = router.ApplyIfMachinesChanged(saved);

                if (machinesChanged)
                {
                    LogMachineReload(loggerFactory, saved);
                }

                return Results.Json(SavedConfigPayload(saved, version, machinesChanged, defaultContextLength, toolRegistry, toolDescriptions, builtInTools, sandbox));
            }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
    }

    // Builds the config the panel asked for from the current one; a section the request leaves out keeps what it had.
    private static FleetConfig BuildUpdatedConfig(FleetConfigUpdateRequest request, FleetConfig current, Dictionary<string, FleetToolConfig>? updatedTools) =>
        current with
        {
            TriageModel = request.TriageModel?.Trim() is { Length: > 0 } triageModel ? triageModel : current.TriageModel,
            Nodes = request.Nodes is { Count: > 0 }
                ? request.Nodes.Select(node =>
                    FleetConfigStore.MergeNode(node, current.Nodes.FirstOrDefault(candidate => candidate.Name == node.Name.Trim()))).ToList()
                : current.Nodes,
            Tools = updatedTools ?? current.Tools,
            // Unlike nodes and tools, an empty object here is meaningful: it removes every server.
            McpServers = request.McpServers is not null
                ? request.McpServers.ToDictionary(kv => kv.Key.Trim(), kv => kv.Value, StringComparer.Ordinal)
                : current.McpServers,
            History = request.History ?? current.History,
            ChatApprovals = request.ChatApprovals ?? current.ChatApprovals,
            WeeklyProbe = request.WeeklyProbe ?? current.WeeklyProbe,
            Plan = request.Plan ?? current.Plan,
            // Like MCP servers, an empty object is meaningful: it removes every command tool.
            CustomTools = request.CustomTools is not null
                ? request.CustomTools.ToDictionary(kv => kv.Key.Trim(), kv => kv.Value, StringComparer.Ordinal)
                : current.CustomTools
        };

    // Logs which machines were just reloaded from the saved config.
    private static void LogMachineReload(ILoggerFactory loggerFactory, FleetConfig saved) =>
        loggerFactory.CreateLogger("AgentFleet.Router").LogInformation(
            "Machines reloaded from the config: {Nodes}.", string.Join(", ", saved.Nodes.Select(node => $"{node.Name} ({node.Model})")));

    // The response to a save: the config as it was saved, with whether the machines went live at once.
    private static object SavedConfigPayload(FleetConfig saved, string version, bool machinesChanged, int defaultContextLength,
        FleetToolRegistry toolRegistry, IReadOnlyDictionary<string, string> toolDescriptions, (string Name, AITool Tool)[] builtInTools, SandboxHolder sandbox)
    {
        const bool restartRequired = false;
        return new
        {
            version,
            defaultContextLength,
            triageModel = saved.TriageModel,
            nodes = saved.Nodes.Select(node => new { node.Name, node.Url, node.Model, node.Purpose, node.Tier, node.Vision, node.Fallback, node.ContextLength, node.Api, node.Caveman, node.Ponytail, node.Workspace, node.Thinking, node.VisionMode, node.OllamaUpdate }),
            tools = ToolsPayload(saved, toolRegistry, toolDescriptions, builtInTools, sandbox),
            mcpServers = saved.McpServerMap,
            mcpStatus = toolRegistry.Mcp.Statuses,
            history = new { deleteAfterDays = saved.History?.DeleteAfterDays ?? 0 },
            customTools = saved.CustomToolMap,
            chatApprovals = saved.ChatApprovalSettings,
            weeklyProbe = saved.WeeklyProbeSettings,
            plan = saved.Plan,
            customStatus = toolRegistry.CustomStatuses,
            restartRequired,
            message = machinesChanged
                ? "Saved and applied. The machines are live now; their status updates within a few seconds."
                : "Saved and applied."
        };
    }

    // Changes one node's context length in place, without saving the whole config.
    private static void MapNodeContextRoute(WebApplication app, FleetConfigStore fleetConfigStore, ReloadableRouter router)
    {
        app.MapPatch("/api/fleet-config/nodes/{name}/context", (string name, FleetConfigContextUpdateRequest request) =>
        {
            FleetContextPatchResult result = fleetConfigStore.PatchNodeContext(name, request.ContextLength, request.IfVersion);
            if (FleetConfigResponses.ContextPatchFailure(result) is { } failure)
            {
                return failure;
            }

            FleetConfig saved = result.Config!;
            router.ApplyIfMachinesChanged(saved);

            return Results.Json(new { name, contextLength = request.ContextLength, version = result.Version });
        });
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
        return properties.EnumerateObject().Select(property => (object)new
        {
            name = property.Name,
            type = property.Value.TryGetProperty("type", out System.Text.Json.JsonElement type)
                ? (type.ValueKind == System.Text.Json.JsonValueKind.Array ? type.EnumerateArray().Select(t => t.GetString()).FirstOrDefault(t => t != "null") : type.GetString()) ?? "string"
                : "string",
            description = property.Value.TryGetProperty("description", out System.Text.Json.JsonElement description) ? description.GetString() : null,
            required = required.Contains(property.Name)
        }).ToList();
    }

    // Everything the Config panel can list: each tool's description, parameters and where it comes from.
    // Built from the code's own tool list, not just the persisted file, so a tool added after
    // the config file was first written still shows up (IsToolEnabled defaults it to on).
    private static object ToolsPayload(FleetConfig config, FleetToolRegistry toolRegistry, IReadOnlyDictionary<string, string> toolDescriptions,
        (string Name, AITool Tool)[] builtInTools, SandboxHolder sandbox) =>
        toolDescriptions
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
