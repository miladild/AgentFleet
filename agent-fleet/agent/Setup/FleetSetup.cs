using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The web UI's setup checklist: the same questions Test-Fleet.ps1 asks, answered by the running backend,
/// each with what to do about it and, where the fleet can do it itself, a button.
/// </summary>
internal sealed partial class FleetSetupService(
    FleetConfigStore configStore,
    FleetSetupProbes probes,
    SandboxHolder sandbox,
    FleetSetupModelSources modelSources)
{
    /// <summary>Builds the whole setup report: the hub, its hardware, each machine, the tools, the network and the model checks.</summary>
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
        // A machine on Strata, Junie Local or Magnitude on this computer does not need Ollama running: it only holds the routing model there.
        bool anyLocal = probes.Fleet.Nodes.Any(node => IsLocal(node.OpenAiEndpoint) && !node.HoldsOneModel);
        bool engineHere = probes.Fleet.Nodes.Any(node => IsLocal(node.OpenAiEndpoint) && node.HoldsOneModel);
        var checks = new List<SetupCheck> { OllamaCheck(up, version, anyLocal, engineHere, hub.OsFamily) };
        checks.AddRange(NodeChecks(await nodes, up, hub));
        checks.AddRange(await TriageDiskAndSandboxChecksAsync(config, hardware, sandboxCheck, cancellationToken));
        checks.AddRange(await CardChecksAsync(cancellationToken));
        checks.AddRange(ToolChecks(config));
        checks.AddRange(McpChecks(mcpStatuses));
        checks.Add(NetworkCheck(hub));
        checks.AddRange(await ModelChecksAsync(nowUtc, cancellationToken));

        NodeHealthSnapshot? fallback = (await nodes).FirstOrDefault(snapshot =>
            probes.Fleet.TryGetNode(snapshot.Name, out FleetNodeDefinition? node) && node.Fallback);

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
        Task.WhenAll(probes.Fleet.Nodes.Select(node =>
            probes.Health.GetNodeAsync(node.Name, cancellationToken, forceProbe: true))).ContinueWith(
            task => (IReadOnlyList<NodeHealthSnapshot>)task.Result, cancellationToken, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

    /// <summary>The checks about model quality: this week against last week, stale measurements, and the weekly fit probe.</summary>
    private async Task<List<SetupCheck>> ModelChecksAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        IReadOnlyList<PlanRecord> plans = modelSources.PlanStore?.ListRecords(nowUtc.AddDays(-14)) ?? [];
        ModelScorecardsResult currentResults = ModelScorecards.Build(plans, nowUtc.AddDays(-7), nowUtc);
        ModelScorecardsResult previousResults = ModelScorecards.Build(plans, nowUtc.AddDays(-14), nowUtc.AddDays(-7));
        IReadOnlyList<ModelRegression> regressions = ModelResults.FindRegressions(currentResults, previousResults);
        string[] staleMeasurements = await StaleMeasurementsAsync(cancellationToken);
        if (modelSources.RegressionNotifier is not null)
        {
            await modelSources.RegressionNotifier.NotifyOnceAsync(regressions, nowUtc);
        }

        var checks = new List<SetupCheck> { ModelResults.Check(regressions, staleMeasurements, nowUtc) };
        if (modelSources.WeeklyFitProbe?.Check() is { } weeklyFit)
        {
            checks.Add(weeklyFit);
        }

        return checks;
    }

    /// <summary>The machines whose latest fit measurement is out of date, as "node (model)" labels.</summary>
    private async Task<string[]> StaleMeasurementsAsync(CancellationToken cancellationToken)
    {
        if (modelSources.FitProbes is null)
        {
            return [];
        }

        return [.. (await Task.WhenAll(probes.Fleet.Nodes.Select(async node =>
        {
            FitProbeLatestResult? latest = await modelSources.FitProbes.LatestAsync(node.Name, cancellationToken);
            return latest?.Stale == true ? $"{node.Name} ({latest.Model})" : null;
        }))).OfType<string>()];
    }

    /// <summary>Describes this computer as the hub: its name, operating system, private address and the addresses the backend listens on.</summary>
    public static HubInfo Hub(IReadOnlyList<string> backendUrls) => new(
        Environment.MachineName,
        HardwareProbe.OsFamily(),
        HubNetwork.PrivateIPv4(),
        backendUrls.Any(url => !IsLoopbackBinding(url)),
        backendUrls);

    private static bool IsLocal(Uri endpoint) =>
        OllamaAddress.TryGetRoot(endpoint.AbsoluteUri, out Uri root) && OllamaAddress.IsThisMachine(root);

    /// <summary>Whether a listening address is reachable only from this computer. Wildcard listeners such as +, * and 0.0.0.0 count as reachable from the network.</summary>
    internal static bool IsLoopbackBinding(string url)
    {
        if (!Uri.TryCreate(url.Replace("://+", "://0.0.0.0").Replace("://*", "://0.0.0.0"), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        return uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether Ollama answers on this computer, and its version when it does.</summary>
    public async Task<(bool Up, string? Version)> LocalOllamaAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            HttpClient client = probes.HttpClients.CreateClient(FleetHealthMonitor.HttpClientName);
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

    /// <summary>Whether Ollama is installed on this computer, as a program on the PATH or as the Ollama app.</summary>
    public static bool OllamaInstalled() => QuickProcess.FindOnPath("ollama") is not null || OllamaApp() is not null;

    /// <summary>The model names an Ollama server at the address has installed; null when the address is not valid or the server cannot be reached.</summary>
    public async Task<IReadOnlyList<string>?> InstalledModelsAsync(string address, CancellationToken cancellationToken)
    {
        if (!OllamaAddress.TryGetRoot(address, out Uri root))
        {
            return null;
        }

        HttpClient client = probes.HttpClients.CreateClient(FleetHealthMonitor.HttpClientName);
        return await OllamaApi.TagsAsync(client, root, TimeSpan.FromSeconds(5), cancellationToken);
    }

    private static string Tagged(string model) => model.Contains(':') ? model : $"{model}:latest";
}
