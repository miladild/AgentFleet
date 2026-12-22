namespace AgentFleet;

/// <summary>
/// Routes that save the whole config and change one node's context length in place, applying the change to the
/// running router.
/// </summary>
internal static partial class ConfigEndpoints
{
    // Saving the whole config, and changing one node's context length in place.
    private static void MapSaveRoutes(WebApplication app, Dependencies dependencies)
    {
        MapSaveConfigRoute(app, dependencies);
        MapNodeContextRoute(app, dependencies.Source.Store, dependencies.Router);
        MapEngineTurnOffRoute(app, dependencies.Engines);
    }

    // What the turn-off of unused engines after the latest machine switch did; the Config panel reads it until it is done.
    private static void MapEngineTurnOffRoute(WebApplication app, EngineTurnOff? engines) =>
        app.MapGroup("/api/fleet-config/engine-turn-off").MapGet("", () => Results.Json(new { report = EngineTurnOffPayload(engines?.Latest) }));

    /// <summary>A turn-off report as the API sends it, or null when there is none.</summary>
    internal static object? EngineTurnOffPayload(EngineTurnOffReport? report) =>
        report is null
            ? null
            : new
            {
                id = report.Id,
                state = report.State,
                items = report.Items.Select(item => new { engine = item.Engine, outcome = item.Outcome, message = item.Message })
            };

    /// <summary>
    /// Starts turning off the engines a save left unused, after the save was applied. Never fails the save: a failure to start is
    /// logged and the save's answer then has no report.
    /// </summary>
    internal static EngineTurnOffReport? StartEngineTurnOff(EngineTurnOff? engines, IReadOnlyList<FleetNodeDefinition> before,
        IReadOnlyList<FleetNodeDefinition> after, string? triageModel, ILogger logger)
    {
        if (engines is null)
        {
            return null;
        }

        try
        {
            return engines.Start(before, after, triageModel);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning(exception, "The engines the machine switch left unused could not be turned off.");
            return null;
        }
    }

    // Saves the whole config from the Config panel and applies it: tools and MCP servers first, then machines and the triage model.
    private static void MapSaveConfigRoute(WebApplication app, Dependencies dependencies) =>
        app.MapGroup("/api/fleet-config").MapPut("", (FleetConfigUpdateRequest request, CancellationToken cancellationToken) =>
            SaveConfigAsync(dependencies, request, cancellationToken));

    private static async Task<IResult> SaveConfigAsync(Dependencies dependencies, FleetConfigUpdateRequest request, CancellationToken cancellationToken)
    {
        FleetConfigStore fleetConfigStore = dependencies.Source.Store;
        ToolSurface surface = dependencies.Tools;
        try
        {
            FleetConfig current = fleetConfigStore.Current;
            Dictionary<string, FleetToolConfig>? updatedTools = FleetConfigStore.MergeToolSwitches(current.Tools, request.Tools);
            FleetConfig updated = BuildUpdatedConfig(request, current, updatedTools);

            if (FirstBuiltInNameClash(updated, surface) is { } clash)
            {
                return Results.BadRequest(new { error = $"{clash} is the name of a built-in tool. Give your tool another name." });
            }

            if (!fleetConfigStore.TrySave(updated, request.IfVersion, out FleetConfig saved, out string version))
            {
                return FleetConfigResponses.VersionConflict(version);
            }

            // Everything here applies now: tools and MCP servers through the tool registry, machines and the
            // triage model by building a new router and swapping it in.
            await surface.Registry.ReloadAsync(cancellationToken);
            // The machines in use until now, read before the new router replaces them.
            IReadOnlyList<FleetNodeDefinition> before = dependencies.Source.Options.Nodes;
            bool machinesChanged = dependencies.Router.ApplyIfMachinesChanged(saved);
            EngineTurnOffReport? engineTurnOff = null;

            if (machinesChanged)
            {
                LogMachineReload(dependencies.LoggerFactory, saved);
                // After a switch to another engine, the engines the machine no longer uses give back its graphics memory. It runs
                // in the background; the answer only says it started.
                engineTurnOff = StartEngineTurnOff(dependencies.Engines, before, dependencies.Source.Options.Nodes, saved.TriageModel,
                    dependencies.LoggerFactory.CreateLogger("AgentFleet.Engines"));
            }

            return Results.Json(SavedConfigPayload(saved, version, new SaveOutcome(machinesChanged, engineTurnOff), dependencies.Source, surface));
        }
        catch (InvalidOperationException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
    }

    private static string? FirstBuiltInNameClash(FleetConfig updated, ToolSurface surface) =>
        updated.CustomToolMap.Keys.FirstOrDefault(name => surface.Descriptions.ContainsKey(name) || name == PlanGate.BlockedToolName);

    /// <summary>Builds the config the panel asked for from the current one; a section the request leaves out keeps what it had.</summary>
    internal static FleetConfig BuildUpdatedConfig(FleetConfigUpdateRequest request, FleetConfig current, Dictionary<string, FleetToolConfig>? updatedTools) =>
        current with
        {
            TriageModel = request.TriageModel?.Trim() is { Length: > 0 } triageModel ? triageModel : current.TriageModel,
            Nodes = request.Nodes is { Count: > 0 }
                ? [.. request.Nodes.Select(node =>
                    FleetConfigStore.MergeNode(node, current.Nodes.FirstOrDefault(candidate => candidate.Name == node.Name.Trim())))]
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
            // The whole limits block is replaced when sent: a field left out (null) goes back to its environment value or default.
            Limits = request.Limits ?? current.Limits,
            // Like MCP servers, an empty object is meaningful: it removes every command tool.
            CustomTools = request.CustomTools is not null
                ? request.CustomTools.ToDictionary(kv => kv.Key.Trim(), kv => kv.Value, StringComparer.Ordinal)
                : current.CustomTools
        };

    // Logs which machines were just reloaded from the saved config.
    private static void LogMachineReload(ILoggerFactory loggerFactory, FleetConfig saved) =>
        loggerFactory.CreateLogger("AgentFleet.Router").LogInformation(
            "Machines reloaded from the config: {Nodes}.", string.Join(", ", saved.Nodes.Select(node => $"{node.Name} ({node.Model})")));

    // What applying a save did: whether the machines went live at once, and the turn-off of unused engines it started.
    private sealed record SaveOutcome(bool MachinesChanged, EngineTurnOffReport? EngineTurnOff);

    // The response to a save: the config as it was saved, with whether the machines went live at once.
    private static object SavedConfigPayload(FleetConfig saved, string version, SaveOutcome outcome, FleetConfigSource source, ToolSurface surface)
    {
        bool machinesChanged = outcome.MachinesChanged;
        FleetToolRegistry toolRegistry = surface.Registry;
        const bool restartRequired = false;
        LimitsPayload limits = LimitsPayloadOf(saved, source.Environment);
        return new
        {
            version,
            defaultContextLength = source.DefaultContextLength,
            triageModel = saved.TriageModel,
            nodes = NodesPayload(saved.Nodes),
            tools = ToolsPayload(saved, surface),
            mcpServers = saved.McpServerMap,
            mcpStatus = toolRegistry.Mcp.Statuses,
            history = new { deleteAfterDays = saved.History?.DeleteAfterDays ?? 0 },
            customTools = saved.CustomToolMap,
            chatApprovals = saved.ChatApprovalSettings,
            weeklyProbe = saved.WeeklyProbeSettings,
            plan = saved.Plan,
            testWriter = TestWriterPayloadOf(saved),
            limits = limits.Limits,
            limitsInEffect = limits.InEffect,
            limitRanges = limits.Ranges,
            customStatus = toolRegistry.CustomStatuses,
            restartRequired,
            engineTurnOff = EngineTurnOffPayload(outcome.EngineTurnOff),
            message = machinesChanged
                ? "Saved and applied. The machines are live now; their status updates within a few seconds."
                : "Saved and applied."
        };
    }

    // Changes one node's context length in place, without saving the whole config.
    private static void MapNodeContextRoute(WebApplication app, FleetConfigStore fleetConfigStore, ReloadableRouter router)
    {
        var group = app.MapGroup("/api/fleet-config/nodes/{name}/context");
        group.MapPatch("", (string name, FleetConfigContextUpdateRequest request) =>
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
}
