using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>Trying a tool out, command tools, and importing MCP servers from other apps.</summary>
internal static class ToolEndpoints
{
    /// <summary>Maps the tool routes: trying a tool, running command tools, testing custom tools, and importing MCP servers.</summary>
    public static void Map(WebApplication app, (string Name, AITool Tool)[] builtInTools, SandboxHolder sandbox, FleetToolRegistry toolRegistry, FleetConfigStore fleetConfigStore)
    {
        // ---- Tools: trying one out, command tools, and importing MCP servers from other apps -----------------------
        Dictionary<string, AITool> builtInByName = builtInTools.ToDictionary(tool => tool.Name, tool => tool.Tool, StringComparer.Ordinal);

        // These need a conversation or a plan around them, so they are not run on their own.
        HashSet<string> notRunnableAlone = new(StringComparer.Ordinal) { "propose_plan", "get_plan", "record_decision", "search_context" };

        MapToolRuns(app, builtInByName, notRunnableAlone, sandbox, toolRegistry);
        MapCustomToolTest(app);
        MapMcpImports(app, toolRegistry, fleetConfigStore);
    }

    private static void MapToolRuns(WebApplication app, Dictionary<string, AITool> builtInByName, HashSet<string> notRunnableAlone, SandboxHolder sandbox, FleetToolRegistry toolRegistry)
    {
        MapPrerequisitesRoute(app);
        MapToolRunRoute(app, builtInByName, notRunnableAlone, sandbox, toolRegistry);
    }

    // Which helper programs are on this computer, so the tool catalog can say what a server needs before it is added.
    private static void MapPrerequisitesRoute(WebApplication app)
    {
        var group = app.MapGroup("/api/tools");
        group.MapGet("/prerequisites", () => Results.Json(new
        {
            npx = QuickProcess.FindOnPath("npx") is not null,
            uvx = QuickProcess.FindOnPath("uvx") is not null,
            docker = QuickProcess.FindOnPath("docker") is not null,
            git = QuickProcess.FindOnPath("git") is not null,
            os = HardwareProbe.OsFamily()
        }));
    }

    // Runs one tool with the given arguments, as the model would, and returns what it would have seen.
    private static void MapToolRunRoute(WebApplication app, Dictionary<string, AITool> builtInByName, HashSet<string> notRunnableAlone, SandboxHolder sandbox, FleetToolRegistry toolRegistry)
    {
        var group = app.MapGroup("/api/tools");
        group.MapPost("/run", async (ToolRunRequest request, CancellationToken cancellationToken) =>
        {
            string name = request.Name?.Trim() ?? string.Empty;
            if (notRunnableAlone.Contains(name))
            {
                return Results.BadRequest(new { error = $"{name} only works inside a conversation or a plan." });
            }

            AIFunction? function = FindRunnableTool(name, builtInByName, sandbox, toolRegistry);
            if (function is null)
            {
                return Results.NotFound(new { error = $"There is no tool called {name} right now." });
            }

            return await RunToolAsync(app.Logger, function, name, request.Arguments, cancellationToken);
        });
    }

    // The sandbox tool is only there when a sandbox executor is configured.
    private static AIFunction? FindRunnableTool(string name, Dictionary<string, AITool> builtInByName, SandboxHolder sandbox, FleetToolRegistry toolRegistry)
    {
        if (name == "run_sandboxed_code" && sandbox.Executor is null)
        {
            return null;
        }

        return builtInByName.TryGetValue(name, out AITool? builtIn)
            ? builtIn as AIFunction
            : toolRegistry.FindAdded(name);
    }

    private static async Task<IResult> RunToolAsync(ILogger logger, AIFunction function, string name, System.Text.Json.JsonElement? arguments, CancellationToken cancellationToken)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        logger.LogInformation("Tool {Tool} run from the web UI.", name);
        try
        {
            object? result = await function.InvokeAsync(ToArguments(arguments), cancellationToken);
            string text = ToolOutputText(result);
            return Results.Json(new { ok = !text.StartsWith("Error", StringComparison.Ordinal), output = text, milliseconds = stopwatch.ElapsedMilliseconds });
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Results.Json(new { ok = false, output = $"Error: {exception.Message}", milliseconds = stopwatch.ElapsedMilliseconds });
        }
    }

    private static AIFunctionArguments ToArguments(System.Text.Json.JsonElement? arguments) =>
        new(arguments is { ValueKind: System.Text.Json.JsonValueKind.Object } values
            ? values.EnumerateObject().ToDictionary(property => property.Name, property => (object?)property.Value.Clone(), StringComparer.Ordinal)
            : new Dictionary<string, object?>(StringComparer.Ordinal));

    private static string ToolOutputText(object? result) => result switch
    {
        null => string.Empty,
        string plain => plain,
        System.Text.Json.JsonElement element => element.ValueKind == System.Text.Json.JsonValueKind.String ? element.GetString() ?? string.Empty : element.ToString(),
        _ => result.ToString() ?? string.Empty
    };

    private static void MapCustomToolTest(WebApplication app)
    {
        var group = app.MapGroup("/api/tools");
        // Runs a command tool that is not saved yet, to try it from the form.
        group.MapPost("/custom/test", async (CustomToolTestRequest request, CancellationToken cancellationToken) =>
        {
            string name = string.IsNullOrWhiteSpace(request.Name) ? "my_tool" : request.Name.Trim();
            try
            {
                CustomToolRunner.Validate(name, request.Tool);
            }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }

            Dictionary<string, string?> values = (request.Arguments ?? new Dictionary<string, string?>())
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
            (string program, IReadOnlyList<string> arguments, _, _) = CustomToolRunner.Prepare(request.Tool, values);
            CustomToolResult result = await CustomToolRunner.RunAsync(request.Tool, values, cancellationToken);
            return Results.Json(new { ok = result.Ok, output = result.Output, milliseconds = result.Milliseconds, ran = string.Join(' ', new[] { program }.Concat(arguments)) });
        });
    }

    private static void MapMcpImports(WebApplication app, FleetToolRegistry toolRegistry, FleetConfigStore fleetConfigStore)
    {
        var group = app.MapGroup("/api/tools");
        group.MapGet("/import", () => Results.Json(McpImport.Scan(fleetConfigStore.Current)));

        group.MapPost("/import", async (McpImportRequest request, CancellationToken cancellationToken) =>
        {
            if (request.Names is not { Count: > 0 })
            {
                return Results.BadRequest(new { error = "Pick at least one server." });
            }

            try
            {
                FleetConfig current = fleetConfigStore.Current;
                IReadOnlyDictionary<string, FleetMcpServerConfig> taken = McpImport.Take(request.Path ?? string.Empty, request.Names, current);
                Dictionary<string, FleetMcpServerConfig> servers = current.McpServerMap.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                foreach ((string name, FleetMcpServerConfig server) in taken)
                {
                    servers[name] = server;
                }

                fleetConfigStore.Save(current with { McpServers = servers });
                IReadOnlyList<McpServerStatus> statuses = await toolRegistry.ReloadAsync(cancellationToken);
                app.Logger.LogInformation("Imported MCP server(s) {Names} from {Path}.", string.Join(", ", taken.Keys), request.Path);
                return Results.Json(new
                {
                    imported = taken.Keys,
                    statuses = statuses.Where(status => taken.ContainsKey(status.Name))
                });
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or System.Text.Json.JsonException)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
    }
}
