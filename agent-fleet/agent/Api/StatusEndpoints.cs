namespace AgentFleet;

/// <summary>Health, the fleet and plan modes, machine status and the log tail.</summary>
internal static class StatusEndpoints
{
    public static void Map(WebApplication app, StatusEndpointServices services)
    {
        MapHealth(app, services.HealthMonitor, services.Options);
        MapModes(app, services.ModeService, services.PlanModeService);
        MapFleetStatus(app, services);
        MapLogTail(app);
    }

    private static void MapHealth(WebApplication app, FleetHealthMonitor healthMonitor, FleetOptions fleetOptions)
    {
        app.MapGet("/health", async (CancellationToken cancellationToken) =>
        {
            IReadOnlyList<NodeHealthSnapshot> nodes = await healthMonitor.GetAllAsync(cancellationToken);
            string fallbackName = fleetOptions.Nodes.Single(node => node.Fallback).Name;
            string status = FleetHealthRollup.Status(nodes, fallbackName);

            return Results.Json(
                new
                {
                    status,
                    nodes = nodes.Select(node => new
                    {
                        name = node.Name,
                        model = node.Model,
                        ready = node.Ready,
                        reachable = node.Reachable,
                        listsModels = node.ModelAvailable,
                        answers = node.Answers,
                        checkedAtUtc = node.CheckedAtUtc,
                        reason = node.Failure,
                        mode = fleetOptions.GetNode(node.Name) is { Vision: true } vision ? vision.VisionMode : null
                    })
                },
                statusCode: status == "unhealthy" ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK);
        });
    }

    private static void MapModes(WebApplication app, FleetModeService modeService, FleetPlanModeService planModeService)
    {
        app.MapGet("/api/fleet-mode", () => Results.Json(new { mode = modeService.Mode.ToString().ToLowerInvariant() }));

        app.MapPost("/api/fleet-mode", (FleetModeRequest request) =>
        {
            if (!Enum.TryParse(request.Mode, ignoreCase: true, out FleetMode parsed))
            {
                return Results.BadRequest(new { error = "mode must be 'conservative' or 'aggressive'." });
            }

            FleetMode before = modeService.Mode;
            modeService.SetMode(parsed);
            // A running plan logs the change at its next round; this line says when and from where it came.
            app.Logger.LogInformation("Hub mode set from {Before} to {After} through the web UI or API.", before, parsed);
            return Results.Json(new { mode = modeService.Mode.ToString().ToLowerInvariant() });
        });

        app.MapGet("/api/plan-mode", () => Results.Json(new { enabled = planModeService.Enabled }));

        app.MapPost("/api/plan-mode", (FleetPlanModeRequest request) =>
        {
            planModeService.SetEnabled(request.Enabled);
            return Results.Json(new { enabled = planModeService.Enabled });
        });
    }

    private static void MapFleetStatus(WebApplication app, StatusEndpointServices services)
    {
        FleetHealthMonitor healthMonitor = services.HealthMonitor;
        FleetOptions fleetOptions = services.Options;
        FleetModeService modeService = services.ModeService;
        FleetPlanModeService planModeService = services.PlanModeService;
        FleetActivityLog activityLog = services.ActivityLog;

        app.MapGet("/api/fleet-status", async (CancellationToken cancellationToken) =>
        {
            IReadOnlyList<NodeHealthSnapshot> nodes = await healthMonitor.GetAllAsync(cancellationToken);
            return Results.Json(new
            {
                mode = modeService.Mode.ToString().ToLowerInvariant(),
                planMode = planModeService.Enabled,
                nodes = nodes.Select(node => new
                {
                    name = node.Name,
                    model = node.Model,
                    tier = fleetOptions.GetNode(node.Name).Tier,
                    ready = node.Ready,
                    reachable = node.Reachable,
                    listsModels = node.ModelAvailable,
                    answers = node.Answers,
                    reason = node.Failure,
                    vision = fleetOptions.GetNode(node.Name).Vision,
                    mode = fleetOptions.GetNode(node.Name) is { Vision: true } visionNode ? visionNode.VisionMode : null,
                    workspace = fleetOptions.GetNode(node.Name).Workspace is not null && !fleetOptions.GetNode(node.Name).Fallback
                }),
                recentActivity = activityLog.Recent().Select(entry => new
                {
                    timestampUtc = entry.TimestampUtc,
                    node = entry.Node,
                    reason = entry.Reason
                })
            });
        });
    }

    private static void MapLogTail(WebApplication app)
    {
        app.MapGet("/api/logs/tail", (int? lines) =>
        {
            int count = Math.Clamp(lines ?? 150, 10, 1000);
            string logsDir = Path.Combine(AppContext.BaseDirectory, "logs");

            string? latestLogFile = Directory.Exists(logsDir)
                ? Directory.EnumerateFiles(logsDir, "agent-*.log")
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault()
                : null;

            if (latestLogFile is null)
            {
                return Results.Json(new { file = (string?)null, lines = Array.Empty<string>() });
            }

            // Explicit FileShare.ReadWrite: Serilog's own file sink has this file open
            // for writing the whole time, so a plain File.OpenRead here would throw.
            using var stream = new FileStream(latestLogFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var allLines = new List<string>();
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                allLines.Add(line);
            }

            return Results.Json(new { file = Path.GetFileName(latestLogFile), lines = allLines.TakeLast(count) });
        });
    }
}
