using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;

namespace AgentFleet;

/// <summary>The service registrations of the fleet backend, in the order they were always made.</summary>
internal static class FleetServiceRegistration
{
    /// <summary>The AG-UI server, the config store and the loaded fleet options. Returns the last two for the rest of the setup.</summary>
    public static (FleetConfigStore ConfigStore, FleetOptions Options) AddFleetCoreServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddAGUIServer();
        // The last-resort handler for unhandled exceptions; app.UseExceptionHandler() in Program.cs runs it.
        builder.Services.AddExceptionHandler<FleetExceptionHandler>();
        var fleetConfigStore = new FleetConfigStore(builder.Configuration);
        builder.Services.AddSingleton(fleetConfigStore);
        FleetOptions fleetOptions = FleetOptions.Load(builder.Configuration, fleetConfigStore);
        builder.Services.AddSingleton(fleetOptions);
        return (fleetConfigStore, fleetOptions);
    }

    /// <summary>The named HTTP clients, each with its own timeout.</summary>
    public static void AddFleetHttpClients(this WebApplicationBuilder builder)
    {
        builder.Services.AddHttpClient(FleetHealthMonitor.HttpClientName, client =>
                client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => MachineConnector.Shared.CreateHandler())
            .AddHttpMessageHandler(OllamaCardGuard);
        ConfigEndpoints.AddModelListClient(builder.Services);
        builder.Services.AddHttpClient(WebTools.HttpClientName, client =>
            client.Timeout = TimeSpan.FromSeconds(20));
        // The model lab calls the Ollama API of the configured machines; redirects are off so a request cannot move to another host.
        builder.Services.AddHttpClient(ModelLabOllama.HttpClientName, client =>
                client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => MachineConnector.Shared.CreateHandler(allowAutoRedirect: false))
            .AddHttpMessageHandler(OllamaCardGuard);
        // The diagram checker starts a Node process on first use, so allow it some time.
        builder.Services.AddHttpClient(FrontendDiagramValidator.HttpClientName, client =>
            client.Timeout = TimeSpan.FromSeconds(30));
        // The Ollama update check and downloads happen only when the owner clicks a button (see OllamaUpdateService).
        builder.Services.AddHttpClient(OllamaUpdateService.ReleaseClientName, client =>
            client.Timeout = TimeSpan.FromSeconds(20));
        builder.Services.AddHttpClient(OllamaUpdateService.DownloadClientName, client =>
            client.Timeout = Timeout.InfiniteTimeSpan);
        // Engine installs download only the pinned release files, after a confirmed click (see EngineInstallService).
        builder.Services.AddHttpClient(EngineDownloader.ClientName, client =>
            client.Timeout = Timeout.InfiniteTimeSpan);
    }

    // Health questions, fit measurements and the model lab load Ollama models too: a Strata server on the same computer unloads first.
    private static OllamaCardGuardHandler OllamaCardGuard(IServiceProvider services) =>
        new(services.GetRequiredService<GraphicsCardGuard>(), services.GetRequiredService<ILoggerFactory>().CreateLogger("AgentFleet.GraphicsCard"));

    /// <summary>The long-lived singletons and hosted services of the runtime.</summary>
    public static void AddFleetRuntimeServices(this WebApplicationBuilder builder, FleetConfigStore fleetConfigStore)
    {
        builder.Services.AddSingleton<FleetPlanStore>();
        // The model lab's training seams. The registrar and the dataset lookup are registered with the rest of the lab.
        builder.Services.AddSingleton<ILabWsl, SystemLabWsl>();
        builder.Services.AddSingleton<ILabWslFiles, SystemLabWslFiles>();
        builder.Services.AddSingleton<MeasuringMachines>();
        // One guard for the backend keeps two models of different servers off the same graphics card (see GraphicsCardGuard).
        builder.Services.AddSingleton(GraphicsCardGuard.Shared);
        builder.Services.AddSingleton<FleetHealthMonitor>();
        builder.Services.AddSingleton(services => new NodeRecovery(
            services.GetRequiredService<FleetHealthMonitor>(),
            services.GetRequiredService<IHttpClientFactory>(),
            new NetworkChecks(),
            MachineConnector.Shared,
            services.GetRequiredService<ILogger<NodeRecovery>>()));
        builder.Services.AddHostedService<FleetHealthBackgroundService>();
        builder.Services.AddSingleton<FleetModeService>();
        builder.Services.AddSingleton<FleetPlanModeService>();
        builder.Services.AddSingleton<FleetActivityLog>();
        builder.Services.AddSingleton<FleetContextStore>();
        builder.Services.AddSingleton<FleetRequestContext>();
        builder.Services.AddSingleton(services => new ContextRetentionService(
            services.GetRequiredService<FleetContextStore>(),
            () => fleetConfigStore.Current.History?.DeleteAfterDays,
            services.GetRequiredService<FleetPlanStore>().UnfinishedContextIds,
            services.GetRequiredService<ILogger<ContextRetentionService>>()));
        builder.Services.AddSingleton<ModelPullService>();
        // The one record of which long job uses the machines (model lab jobs, fit measurements, Ollama updates; see LabJobGate).
        builder.Services.AddSingleton<LabJobGate>();
        builder.Services.AddSingleton(services => new FitProbeDependencies(
            services.GetRequiredService<FleetOptions>(),
            services.GetRequiredService<FleetPlanStore>(),
            services.GetRequiredService<FleetConfigStore>(),
            services.GetRequiredService<IHttpClientFactory>(),
            services.GetRequiredService<LabJobGate>()));
        builder.Services.AddSingleton<FitProbeService>();
        // The model lab's variant records sit in the lab folder. One store instance is shared, so its lock covers every writer.
        builder.Services.AddSingleton(services => new ModelLabStore(
            Path.Combine(services.GetRequiredService<FitProbeService>().LabDirectory, "model-lab-variants.json")));
        builder.Services.AddSingleton<IModelLabRegistrar>(services => new ModelLabRegistrar(
            services.GetRequiredService<FleetOptions>(),
            services.GetRequiredService<ModelLabStore>(),
            services.GetRequiredService<IHttpClientFactory>(),
            ModelLabOllama.LocalRoot(builder.Configuration)));
        // The plan notices are built once, so the plan runner and the weekly fit measurement share one webhook.
        builder.Services.AddSingleton(services =>
        {
            var (notifier, webhook) = FleetPlanNotices.Create(fleetConfigStore, services.GetRequiredService<ILoggerFactory>());
            return new FleetPlanNoticeSet(notifier, webhook);
        });
        // The weekly fit measurement of the workers (see WeeklyFitProbeService). The host starts and stops it; it stays off
        // unless the config's weeklyProbe block turns it on.
        builder.Services.AddSingleton(services => new WeeklyFitProbeService(
            services.GetRequiredService<FitProbeService>(),
            services.GetRequiredService<FitProbeDependencies>(),
            TimeProvider.System,
            services.GetRequiredService<FleetPlanNoticeSet>().Webhook,
            services.GetRequiredService<ILoggerFactory>().CreateLogger("AgentFleet.WeeklyFitProbe")));
        builder.Services.AddHostedService(services => services.GetRequiredService<WeeklyFitProbeService>());
        // Chat tool calls can wait for the user when the config turns that on (see ChatApprovals). The wait is read at each call.
        builder.Services.AddSingleton(services => new ChatApprovals(
            TimeProvider.System,
            () => fleetConfigStore.Current.ChatApprovalSettings.TimeoutSeconds,
            services.GetRequiredService<ILoggerFactory>().CreateLogger("AgentFleet.ChatApprovals")));
        builder.Services.AddHostedService(services => services.GetRequiredService<ContextRetentionService>());
    }
}
