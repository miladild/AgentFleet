using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The web UI's setup checklist: the same questions Test-Fleet.ps1 asks, answered by the running backend,
/// each with what to do about it and, where the fleet can do it itself, a button.
/// </summary>
internal sealed partial class FleetSetupService(
    FleetConfigStore configStore,
    FleetOptions fleetOptions,
    FleetHealthMonitor healthMonitor,
    SandboxHolder sandbox,
    IHttpClientFactory httpClientFactory,
    FleetPlanStore? planStore = null,
    FitProbeService? fitProbes = null,
    ModelRegressionNotifier? modelRegressionNotifier = null,
    WeeklyFitProbeService? weeklyFitProbe = null)
{
    public const string Ok = "ok";
    public const string Warn = "warn";
    public const string Fail = "fail";
    public const string Info = "info";

    public async Task<SetupReport> BuildAsync(
        IReadOnlyList<McpServerStatus> mcpStatuses,
        IReadOnlyList<string> backendUrls,
        CancellationToken cancellationToken)
    {
        FleetConfig config = configStore.Current;
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        HardwareInfo hardware = await HardwareProbe.ReadAsync(cancellationToken);
        HubInfo hub = Hub(backendUrls);

        Task<(bool Up, string? Version)> localOllama = LocalOllamaAsync(cancellationToken);
        Task<IReadOnlyList<NodeHealthSnapshot>> nodes = ProbeNodesAsync(cancellationToken);
        Task<SetupCheck?> sandboxCheck = SandboxCheckAsync(cancellationToken);

        (bool up, string? version) = await localOllama;
        bool anyLocal = fleetOptions.Nodes.Any(node => IsLocal(node.OpenAiEndpoint));
        var checks = new List<SetupCheck> { OllamaCheck(up, version, anyLocal, hub.OsFamily) };
        checks.AddRange(NodeChecks(await nodes, up, hub));
        checks.AddRange(await TriageDiskAndSandboxChecksAsync(config, hardware, sandboxCheck, cancellationToken));
        checks.AddRange(ToolChecks(config));
        checks.AddRange(McpChecks(mcpStatuses));
        checks.Add(NetworkCheck(hub));
        checks.AddRange(await ModelChecksAsync(nowUtc, cancellationToken));

        NodeHealthSnapshot? fallback = (await nodes).FirstOrDefault(snapshot =>
            fleetOptions.TryGetNode(snapshot.Name, out FleetNodeDefinition? node) && node.Fallback);

        return new SetupReport(
            configStore.Seeded,
            fallback?.Ready == true,
            hardware,
            ModelAdvisor.ForCoding(hardware),
            ModelAdvisor.DefaultTriageModel,
            hub,
            checks);
    }

    private async Task<List<SetupCheck>> TriageDiskAndSandboxChecksAsync(FleetConfig config, HardwareInfo hardware, Task<SetupCheck?> sandboxCheck, CancellationToken cancellationToken)
    {
        var checks = new List<SetupCheck>();
        if (await TriageCheckAsync(config, cancellationToken) is { } triage)
        {
            checks.Add(triage);
        }

        if (DiskCheck(hardware) is { } disk)
        {
            checks.Add(disk);
        }

        if (await sandboxCheck is { } sandboxResult)
        {
            checks.Add(sandboxResult);
        }

        return checks;
    }

    /// <summary>Asks every configured machine for its health at once, forcing a fresh probe.</summary>
    private Task<IReadOnlyList<NodeHealthSnapshot>> ProbeNodesAsync(CancellationToken cancellationToken) =>
        Task.WhenAll(fleetOptions.Nodes.Select(node =>
            healthMonitor.GetNodeAsync(node.Name, cancellationToken, forceProbe: true))).ContinueWith(
            task => (IReadOnlyList<NodeHealthSnapshot>)task.Result, cancellationToken, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

    /// <summary>The checks about model quality: this week against last week, stale measurements, and the weekly fit probe.</summary>
    private async Task<List<SetupCheck>> ModelChecksAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        IReadOnlyList<PlanRecord> plans = planStore?.ListRecords() ?? [];
        ModelScorecardsResult currentResults = ModelScorecards.Build(plans, nowUtc.AddDays(-7), nowUtc);
        ModelScorecardsResult previousResults = ModelScorecards.Build(plans, nowUtc.AddDays(-14), nowUtc.AddDays(-7));
        IReadOnlyList<ModelRegression> regressions = ModelResults.FindRegressions(currentResults, previousResults);
        string[] staleMeasurements = await StaleMeasurementsAsync(cancellationToken);
        if (modelRegressionNotifier is not null)
        {
            await modelRegressionNotifier.NotifyOnceAsync(regressions, nowUtc);
        }

        var checks = new List<SetupCheck> { ModelResults.Check(regressions, staleMeasurements, nowUtc) };
        if (weeklyFitProbe?.Check() is { } weeklyFit)
        {
            checks.Add(weeklyFit);
        }

        return checks;
    }

    /// <summary>The machines whose latest fit measurement is out of date, as "node (model)" labels.</summary>
    private async Task<string[]> StaleMeasurementsAsync(CancellationToken cancellationToken)
    {
        if (fitProbes is null)
        {
            return [];
        }

        return (await Task.WhenAll(fleetOptions.Nodes.Select(async node =>
        {
            FitProbeLatestResult? latest = await fitProbes.LatestAsync(node.Name, cancellationToken);
            return latest?.Stale == true ? $"{node.Name} ({latest.Model})" : null;
        }))).OfType<string>().ToArray();
    }

    public static HubInfo Hub(IReadOnlyList<string> backendUrls) => new(
        Environment.MachineName,
        HardwareProbe.OsFamily(),
        HubNetwork.PrivateIPv4(),
        backendUrls.Any(url => !IsLoopbackBinding(url)),
        backendUrls);

    private static bool IsLocal(Uri endpoint) =>
        OllamaAddress.TryGetRoot(endpoint.AbsoluteUri, out Uri root) && OllamaAddress.IsThisMachine(root);

    internal static bool IsLoopbackBinding(string url)
    {
        if (!Uri.TryCreate(url.Replace("://+", "://0.0.0.0").Replace("://*", "://0.0.0.0"), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<(bool Up, string? Version)> LocalOllamaAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            HttpClient client = httpClientFactory.CreateClient(FleetHealthMonitor.HttpClientName);
            using HttpResponseMessage response = await client.GetAsync("http://127.0.0.1:11434/api/version", timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return (false, null);
            }

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return (true, document.RootElement.TryGetProperty("version", out JsonElement version) ? version.GetString() : null);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            return (false, null);
        }
    }

    /// <summary>Where Ollama's program is when it is installed but not running, for the Start button.</summary>
    public static string? OllamaApp()
    {
        if (OperatingSystem.IsWindows())
        {
            string app = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ollama", "ollama app.exe");
            return File.Exists(app) ? app : null;
        }

        return OperatingSystem.IsMacOS() && Directory.Exists("/Applications/Ollama.app") ? "/Applications/Ollama.app" : null;
    }

    public static bool OllamaInstalled() => QuickProcess.FindOnPath("ollama") is not null || OllamaApp() is not null;

    public async Task<IReadOnlyList<string>?> InstalledModelsAsync(string address, CancellationToken cancellationToken)
    {
        if (!OllamaAddress.TryGetRoot(address, out Uri root))
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            HttpClient client = httpClientFactory.CreateClient(FleetHealthMonitor.HttpClientName);
            using HttpResponseMessage response = await client.GetAsync(OllamaAddress.Endpoint(root, "api/tags"), timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
            return document.RootElement.TryGetProperty("models", out JsonElement models) && models.ValueKind == JsonValueKind.Array
                ? models.EnumerateArray().Select(model => model.TryGetProperty("name", out JsonElement name) ? name.GetString() : null)
                    .OfType<string>().ToList()
                : [];
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    private static string Tagged(string model) => model.Contains(':') ? model : $"{model}:latest";
}
