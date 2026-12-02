namespace AgentFleet;

/// <summary>The setup checklist in the web UI: model downloads and starting Ollama.</summary>
internal static class SetupEndpoints
{
    /// <summary>Maps the setup routes, including starting Ollama and downloading a model.</summary>
    public static void Map(WebApplication app, SetupEndpointServices services)
    {
        var group = app.MapGroup("/api/setup");
        FleetSetupService setupService = services.SetupService;
        FleetToolRegistry toolRegistry = services.ToolRegistry;
        IReadOnlyList<string> BackendUrls() =>
            app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>()
                .Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()?.Addresses.ToList() ?? [];

        group.MapGet("", async (CancellationToken cancellationToken) =>
            Results.Json(await setupService.BuildAsync(toolRegistry.Mcp.Statuses, BackendUrls(), cancellationToken)));

        group.MapGet("/hub", () => Results.Json(FleetSetupService.Hub(BackendUrls())));

        MapModelPullRoutes(app, services.ModelPulls, services.Options);
        MapStartOllamaRoute(app, setupService, services.HealthMonitor);
    }

    private static void MapStartOllamaRoute(WebApplication app, FleetSetupService setupService, FleetHealthMonitor healthMonitor)
    {
        var group = app.MapGroup("/api/setup");
        group.MapPost("/start-ollama", async (CancellationToken cancellationToken) =>
        {
            // A service runs in its own session and account: a program it opens would not be the user's Ollama.
            if (Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
            {
                return Results.BadRequest(new { error = "The fleet runs as a Windows service, which cannot open programs on your desktop. Start Ollama from the Start menu." });
            }

            string? ollamaApp = FleetSetupService.OllamaApp();
            if (ollamaApp is null)
            {
                return Results.BadRequest(new { error = "Ollama's app was not found on this computer. Install it from https://ollama.com/download." });
            }

            try
            {
                OpenOllamaApp(ollamaApp);
            }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return Results.BadRequest(new { error = $"Could not start Ollama: {exception.Message}" });
            }

            return await WaitForOllamaAsync(setupService, healthMonitor, cancellationToken);
        });
    }

    private static void MapModelPullRoutes(WebApplication app, ModelPullService modelPulls, FleetOptions fleetOptions)
    {
        var group = app.MapGroup("/api/setup");
        group.MapPost("/pull", (ModelPullRequest request) =>
        {
            if (!OllamaAddress.TryGetRoot(request.Url, out Uri root))
            {
                return Results.BadRequest(new { error = "url must be the machine's address, for example http://192.0.2.20:11434." });
            }

            if (NodeVisionMode.IsTurnedOffAt(fleetOptions.Nodes, root))
            {
                return Results.BadRequest(new { error = NodeVisionMode.TurnedOffRefusal });
            }

            try
            {
                return Results.Json(modelPulls.Start(root, request.Model ?? string.Empty));
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

        group.MapGet("/pulls", () => Results.Json(modelPulls.List()));

        group.MapPost("/pulls/{id}/cancel", (string id) => modelPulls.Cancel(id) ? Results.Ok() : Results.NotFound());
    }

    private static void OpenOllamaApp(string ollamaApp)
    {
        using System.Diagnostics.Process? started = OperatingSystem.IsMacOS()
            ? System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("open", ["-a", ollamaApp]) { UseShellExecute = false })
            : System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ollamaApp) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(ollamaApp)! });
    }

    /// <summary>Polls the local Ollama for up to fifteen seconds after it was started.</summary>
    private static async Task<IResult> WaitForOllamaAsync(FleetSetupService setupService, FleetHealthMonitor healthMonitor, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < 30; attempt++)
        {
            if ((await setupService.LocalOllamaAsync(cancellationToken)).Up)
            {
                healthMonitor.Forget();
                return Results.Json(new { started = true, message = "Ollama is running." });
            }

            await Task.Delay(500, cancellationToken);
        }

        return Results.Json(new { started = false, message = "Ollama was started but has not answered yet. Give it a few seconds and check again." });
    }
}
