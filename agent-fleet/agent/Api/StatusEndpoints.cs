namespace AgentFleet;

/// <summary>Health, the fleet and plan modes, machine status and the log tail.</summary>
internal static class StatusEndpoints
{
    /// <summary>Maps the status routes: health, fleet and plan modes, machine status and the log tail.</summary>
    public static void Map(WebApplication app, StatusEndpointServices services)
    {
        MapHealth(app, services.HealthMonitor, services.Options);
        MapModes(app, services.ModeService, services.PlanModeService);
        MapFleetStatus(app, services);
        MapLogTail(app);
    }

    // Null for a machine that is up: a probe on request can find it back before the background check does.
    private static NodeDiagnosis? DiagnosisOf(FleetHealthMonitor healthMonitor, NodeHealthSnapshot node) =>
        !node.Ready && !node.TurnedOff && healthMonitor.TryGetDiagnosis(node.Name, out NodeDiagnosis? diagnosis) ? diagnosis : null;

    // What a Junie Local or Strata machine's engine last said about its model, for the machines list. Null for any other machine, and for one whose
    // status was not read in the last minute. Only the fixed phase word and numbers are given: nothing the engine wrote as text.
    private static object? EngineView(FleetHealthMonitor healthMonitor, string nodeName) =>
        healthMonitor.TryGetEngineState(nodeName, out EngineState? state)
            ? new
            {
                activity = state.Activity.ToString().ToLowerInvariant(),
                running = state.Running,
                waiting = state.Waiting,
                gpuFreeMiB = state.GpuFreeMiB,
                gpuTotalMiB = state.GpuTotalMiB,
                contextLimit = state.ContextLimit,
                readAtUtc = state.ReadAtUtc
            }
            : null;

    private static void MapHealth(WebApplication app, FleetHealthMonitor healthMonitor, FleetOptions fleetOptions)
    {
        var group = app.MapGroup("/health");
        group.MapGet("", async (CancellationToken cancellationToken) =>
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
                        diagnosis = DiagnosisOf(healthMonitor, node),
                        engine = EngineView(healthMonitor, node.Name),
                        mode = fleetOptions.GetNode(node.Name) is { Vision: true } vision ? vision.VisionMode : null
                    })
                },
                statusCode: status == "unhealthy" ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status200OK);
        });
    }

    private static void MapModes(WebApplication app, FleetModeService modeService, FleetPlanModeService planModeService)
    {
        var fleetModeGroup = app.MapGroup("/api/fleet-mode");
        var planModeGroup = app.MapGroup("/api/plan-mode");
        fleetModeGroup.MapGet("", () => Results.Json(new { mode = modeService.Mode.ToString().ToLowerInvariant() }));

        fleetModeGroup.MapPost("", (FleetModeRequest request) =>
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

        planModeGroup.MapGet("", () => Results.Json(new { enabled = planModeService.Enabled }));

        planModeGroup.MapPost("", (FleetPlanModeRequest request) =>
        {
            planModeService.SetEnabled(request.Enabled);
            return Results.Json(new { enabled = planModeService.Enabled });
        });
    }

    private static void MapFleetStatus(WebApplication app, StatusEndpointServices services)
    {
        var group = app.MapGroup("/api/fleet-status");
        FleetHealthMonitor healthMonitor = services.HealthMonitor;
        FleetOptions fleetOptions = services.Options;
        FleetModeService modeService = services.ModeService;
        FleetPlanModeService planModeService = services.PlanModeService;
        FleetActivityLog activityLog = services.ActivityLog;
        EngineControl engines = services.Engines;

        group.MapGet("", async (CancellationToken cancellationToken) =>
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
                    diagnosis = DiagnosisOf(healthMonitor, node),
                    engine = EngineView(healthMonitor, node.Name),
                    // The machine's engine is one the fleet can start on this computer, when the owner asks (see MachineEngineEndpoints).
                    canStartEngine = engines.Describe(fleetOptions.GetNode(node.Name)).CanStart,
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
        var group = app.MapGroup("/api/logs/tail");
        group.MapGet("", (int? lines) =>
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
            return Results.Json(new { file = Path.GetFileName(latestLogFile), lines = TailLines(stream, count) });
        });
    }

    /// <summary>
    /// The last <paramref name="count"/> lines of a UTF-8 text stream. Reads back from the end in blocks until it holds more line
    /// breaks than lines asked for, so a day's log that has grown large is not read whole for every refresh of the panel.
    /// </summary>
    internal static IReadOnlyList<string> TailLines(Stream stream, int count)
    {
        const int Block = 64 * 1024;
        long start = stream.Length;
        int breaks = 0;
        var buffer = new byte[Block];
        while (start > 0 && breaks <= count)
        {
            int size = (int)Math.Min(Block, start);
            start -= size;
            stream.Position = start;
            stream.ReadExactly(buffer, 0, size);
            breaks += buffer.AsSpan(0, size).Count((byte)'\n');
        }

        stream.Position = start;
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: start == 0, leaveOpen: true);
        var lines = new List<string>();
        string? line;
        bool first = true;
        while ((line = reader.ReadLine()) is not null)
        {
            // The first line read from part way into the file is the end of a line that started before the block.
            if (first && start > 0)
            {
                first = false;
                continue;
            }

            first = false;
            lines.Add(line);
        }

        return lines.Count > count ? lines[^count..] : lines;
    }
}
