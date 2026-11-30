using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The web UI's setup checklist: the same questions Test-Fleet.ps1 asks, answered by the running backend,
/// each with what to do about it and, where the fleet can do it itself, a button.
/// </summary>
internal sealed class FleetSetupService(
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
        var checks = new List<SetupCheck>();

        Task<(bool Up, string? Version)> localOllama = LocalOllamaAsync(cancellationToken);
        Task<IReadOnlyList<NodeHealthSnapshot>> nodes = Task.WhenAll(fleetOptions.Nodes.Select(node =>
            healthMonitor.GetNodeAsync(node.Name, cancellationToken, forceProbe: true))).ContinueWith(
            task => (IReadOnlyList<NodeHealthSnapshot>)task.Result, cancellationToken, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        Task<SetupCheck?> sandboxCheck = SandboxCheckAsync(cancellationToken);

        bool anyLocal = fleetOptions.Nodes.Any(node => IsLocal(node.OpenAiEndpoint));
        (bool up, string? version) = await localOllama;
        checks.Add(OllamaCheck(up, version, anyLocal, hub.OsFamily));

        foreach (NodeHealthSnapshot snapshot in await nodes)
        {
            if (fleetOptions.TryGetNode(snapshot.Name, out FleetNodeDefinition? node))
            {
                checks.Add(NodeCheck(node, snapshot, up, hub));
            }
        }

        if (await TriageCheckAsync(config, cancellationToken) is { } triage)
        {
            checks.Add(triage);
        }

        if (hardware.FreeDiskGb is { } free && free < 15)
        {
            checks.Add(new SetupCheck("disk", "machines", free < 5 ? Fail : Warn,
                $"Only {free:0.#} GB free where Ollama keeps models",
                $"Models are several gigabytes each and are stored in {hardware.ModelsFolder}.",
                "Free up space on that drive, or move Ollama's models elsewhere by setting OLLAMA_MODELS to a folder on a bigger drive and restarting Ollama."));
        }

        if (await sandboxCheck is { } sandboxResult)
        {
            checks.Add(sandboxResult);
        }

        checks.AddRange(ToolChecks(config));
        checks.AddRange(McpChecks(mcpStatuses));
        checks.Add(NetworkCheck(hub));

        IReadOnlyList<PlanRecord> plans = planStore?.ListRecords() ?? [];
        ModelScorecardsResult currentResults = ModelScorecards.Build(plans, nowUtc.AddDays(-7), nowUtc);
        ModelScorecardsResult previousResults = ModelScorecards.Build(plans, nowUtc.AddDays(-14), nowUtc.AddDays(-7));
        IReadOnlyList<ModelRegression> regressions = ModelResults.FindRegressions(currentResults, previousResults);
        string[] staleMeasurements = fitProbes is null
            ? []
            : (await Task.WhenAll(fleetOptions.Nodes.Select(async node =>
            {
                FitProbeLatestResult? latest = await fitProbes.LatestAsync(node.Name, cancellationToken);
                return latest?.Stale == true ? $"{node.Name} ({latest.Model})" : null;
            }))).OfType<string>().ToArray();
        if (modelRegressionNotifier is not null)
        {
            await modelRegressionNotifier.NotifyOnceAsync(regressions, nowUtc);
        }
        checks.Add(ModelResults.Check(regressions, staleMeasurements, nowUtc));
        if (weeklyFitProbe?.Check() is { } weeklyFit)
        {
            checks.Add(weeklyFit);
        }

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

    private static SetupCheck OllamaCheck(bool up, string? version, bool anyLocal, string osFamily)
    {
        if (up)
        {
            return new SetupCheck("ollama", "machines", Ok, $"Ollama {version} is running on this computer".Replace("  ", " "),
                "It runs the models. The fleet talks to it on port 11434.");
        }

        string status = anyLocal ? Fail : Info;
        if (OllamaInstalled())
        {
            string how = osFamily switch
            {
                "windows" => "Start Ollama from the Start menu (it sits in the notification area), or press Start Ollama.",
                "macos" => "Open the Ollama app, or press Start Ollama.",
                _ => "Start its service: sudo systemctl start ollama (or run ollama serve in a terminal)."
            };
            return new SetupCheck("ollama", "machines", status, "Ollama is installed but not running",
                anyLocal ? "This computer serves a model, so Ollama has to be running here." : "Not needed here: your machines are other computers.",
                how, osFamily == "linux" ? "sudo systemctl start ollama" : null,
                OllamaApp() is not null ? new SetupAction("start-ollama", "Start Ollama") : null);
        }

        string install = osFamily switch
        {
            "windows" => "Download it from https://ollama.com/download and run the installer, or in PowerShell: winget install Ollama.Ollama. Then press Check again.",
            "macos" => "Download it from https://ollama.com/download, open it once, then press Check again.",
            _ => "Install it with the command below (from ollama.com), then press Check again."
        };
        return new SetupCheck("ollama", "machines", status, "Ollama is not installed on this computer",
            anyLocal ? "Ollama runs the models, and this computer is set to serve one." : "Not needed here: your machines are other computers.",
            install,
            osFamily switch
            {
                "windows" => "winget install Ollama.Ollama",
                "linux" => "curl -fsSL https://ollama.com/install.sh | sh",
                _ => null
            });
    }

    internal static SetupCheck NodeCheck(FleetNodeDefinition node, NodeHealthSnapshot snapshot, bool localOllamaUp, HubInfo hub)
    {
        string where = IsLocal(node.OpenAiEndpoint) ? "this computer" : node.OpenAiEndpoint.Host;
        if (snapshot.TurnedOff)
        {
            return new SetupCheck($"node:{node.Name}", "machines", Info, $"{node.Name}: vision machine turned off",
                "It is not contacted and takes no graphics memory. Images are answered with a note saying so until it is turned on.");
        }

        if (snapshot.Ready)
        {
            return new SetupCheck($"node:{node.Name}", "machines", Ok, $"{node.Name}: {node.Model} is ready",
                $"On {where}.");
        }

        if (snapshot.Failure is "slow" or "request_failed")
        {
            return new SetupCheck($"node:{node.Name}", "machines", Warn, $"{node.Name}: resting after a failed request",
                snapshot.Failure == "slow"
                    ? $"A request to {node.Model} on {where} took longer than the time limit, so the fleet uses the fallback machine for ten minutes. " +
                      "Usually the model does not fit in that machine's graphics memory with the context it needed."
                    : $"A request to {node.Model} on {where} failed, so the fleet uses the fallback machine for a minute.",
                "A smaller model, or a smaller contextLength for this machine, keeps it in graphics memory. The backend log says what happened.");
        }

        if (snapshot.Failure == "model_missing")
        {
            double? size = ModelAdvisor.DownloadGb(node.Model);
            return new SetupCheck($"node:{node.Name}", "machines", Fail, $"{node.Name}: {node.Model} is not downloaded yet",
                $"Ollama answers on {where}, but this model is not there yet{(size is { } gb ? $" (about {gb:0.#} GB)" : string.Empty)}.",
                "Download it here, or pick a model that is already installed under Machines.",
                $"ollama pull {node.Model}",
                new SetupAction("pull", $"Download {node.Model}", node.OpenAiEndpoint.AbsoluteUri, node.Model));
        }

        if (IsLocal(node.OpenAiEndpoint))
        {
            return new SetupCheck($"node:{node.Name}", "machines", Fail, $"{node.Name}: Ollama on this computer is not answering",
                localOllamaUp ? $"Ollama runs, but not at {node.OpenAiEndpoint}." : "See the Ollama item above.",
                localOllamaUp ? "Check the address under Machines: it is normally http://127.0.0.1:11434/v1." : null);
        }

        string hubAddress = hub.Addresses.FirstOrDefault() ?? "<this computer's address>";
        return new SetupCheck($"node:{node.Name}", "machines", Fail, $"{node.Name}: cannot reach {where}",
            $"Nothing answered at {node.OpenAiEndpoint.Host}:{node.OpenAiEndpoint.Port} ({snapshot.Failure}). The computer may be off or asleep, " +
            "Ollama may not be listening on the network, or its firewall may not let this computer in.",
            $"On {where}: install Ollama, then run the worker setup from Agent Fleet's scripts folder, with this computer's address. " +
            "It makes Ollama listen on the network and lets only this computer through the firewall. The command below is for a Windows machine " +
            $"(PowerShell as administrator); on Linux: sudo bash scripts/setup-worker.sh --allow-from {hubAddress}. Machines, Add a machine, has the details.",
            $@".\scripts\Setup-Worker.ps1 -AllowFrom {hubAddress} -KeepAwake");
    }

    private async Task<SetupCheck?> TriageCheckAsync(FleetConfig config, CancellationToken cancellationToken)
    {
        if (config.Nodes.Count(node => !node.Vision) < 2 || fleetOptions.Nodes.FirstOrDefault(node => node.Fallback) is not { } fallback)
        {
            return null;
        }

        IReadOnlyList<string>? installed = await InstalledModelsAsync(fallback.OpenAiEndpoint.AbsoluteUri, cancellationToken);
        if (installed is null)
        {
            return null; // The fallback machine's own check already says it is unreachable.
        }

        string wanted = Tagged(config.TriageModel);
        if (installed.Any(model => Tagged(model) == wanted))
        {
            return new SetupCheck("triage", "machines", Ok, $"Routing model {config.TriageModel} is ready",
                $"It picks a machine for each message, on {fallback.Name}.");
        }

        double? size = ModelAdvisor.DownloadGb(config.TriageModel);
        return new SetupCheck("triage", "machines", Fail, $"Routing model {config.TriageModel} is not downloaded",
            $"With more than one machine, a small model on {fallback.Name} picks which one answers each message. Until it is there, everything goes to {fallback.Name}" +
            (size is { } gb ? $". It is about {gb:0.#} GB." : "."),
            "Download it, or pick another small model under Routing.",
            $"ollama pull {config.TriageModel}",
            new SetupAction("pull", $"Download {config.TriageModel}", fallback.OpenAiEndpoint.AbsoluteUri, config.TriageModel));
    }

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

    private async Task<SetupCheck?> SandboxCheckAsync(CancellationToken cancellationToken)
    {
        DockerSandboxOptions options = sandbox.Options;
        var setUp = new SetupAction("tab", "Sandbox settings", Tab: "sandbox");
        switch (options.Mode)
        {
            case SandboxMode.Off:
                return new SetupCheck("sandbox", "sandbox", Info, "The code sandbox is off",
                    "run_sandboxed_code, which runs snippets in a throwaway Docker container, is not offered. Everything else works.",
                    "Optional: install Docker here, or use Docker on another machine over SSH.", Action: setUp with { Label = "Set it up" });
            case SandboxMode.Local:
                SandboxProbe probe = await SandboxSetup.ProbeLocalDockerAsync(cancellationToken);
                return probe.Ok
                    ? new SetupCheck("sandbox", "sandbox", Ok, $"Code sandbox: Docker {probe.Detail} on this computer",
                        "Snippets run in a locked-down, throwaway container.", Action: setUp)
                    : new SetupCheck("sandbox", "sandbox", Warn, "Code sandbox: Docker is not ready", probe.Detail, probe.Hint, Action: setUp);
            default:
                return options.HostKey is null
                    ? new SetupCheck("sandbox", "sandbox", Warn, $"Code sandbox: Docker on {options.Host} over SSH",
                        "The fleet does not know that machine's identity yet, so it cannot tell it apart from an impostor.",
                        "Open Sandbox settings and press Test, then Save: the fleet remembers the machine's key and refuses a different one.", Action: setUp)
                    : new SetupCheck("sandbox", "sandbox", Ok, $"Code sandbox: Docker on {options.Host} over SSH",
                        $"As {options.User}, with a key. The machine's identity is remembered.", Action: setUp);
        }
    }

    private static IReadOnlyList<SetupCheck> ToolChecks(FleetConfig config)
    {
        var checks = new List<SetupCheck>();
        string os = HardwareProbe.OsFamily();

        if (config.IsToolEnabled("run_git_command") && QuickProcess.FindOnPath("git") is null)
        {
            checks.Add(new SetupCheck("git", "tools", Warn, "git is not installed",
                "The run_git_command tool needs it.",
                "Install git, then restart the fleet so it sees it.",
                os switch { "windows" => "winget install Git.Git", "macos" => "xcode-select --install", _ => "sudo apt install git" }));
        }

        IEnumerable<string> commands = config.McpServerMap.Values
            .Where(server => server.Enabled && server.Type == "stdio" && server.Command is not null)
            .Select(server => Path.GetFileNameWithoutExtension(server.Command!).ToLowerInvariant());
        HashSet<string> used = commands.ToHashSet(StringComparer.Ordinal);

        if ((used.Contains("npx") || used.Contains("node")) && QuickProcess.FindOnPath("npx") is null)
        {
            checks.Add(new SetupCheck("npx", "tools", Fail, "Node.js is not on the backend's PATH",
                "An MCP server you added starts with npx, which comes with Node.js.",
                "Install Node.js 20 or newer (https://nodejs.org). If it is installed, the backend's account cannot see it: restart the fleet after installing.",
                os == "windows" ? "winget install OpenJS.NodeJS.LTS" : null));
        }

        if ((used.Contains("uvx") || used.Contains("uv")) && QuickProcess.FindOnPath("uvx") is null)
        {
            checks.Add(new SetupCheck("uvx", "tools", Fail, "uv is not installed",
                "An MCP server you added starts with uvx, which comes with uv (a Python tool runner).",
                "Install uv, then restart the fleet so it sees it.",
                os == "windows" ? "winget install astral-sh.uv" : "curl -LsSf https://astral.sh/uv/install.sh | sh"));
        }

        if (used.Contains("docker") && QuickProcess.FindOnPath("docker") is null)
        {
            checks.Add(new SetupCheck("docker-mcp", "tools", Fail, "Docker is not installed",
                "An MCP server you added starts with docker.", "Install Docker Desktop (Windows, macOS) or Docker Engine (Linux)."));
        }

        return checks;
    }

    private static IEnumerable<SetupCheck> McpChecks(IReadOnlyList<McpServerStatus> statuses)
    {
        foreach (McpServerStatus status in statuses.Where(status => status.Enabled && !status.Connected))
        {
            string firstLine = (status.Error ?? "It did not start.").Split('\n')[0];
            yield return new SetupCheck($"mcp:{status.Name}", "tools", Fail, $"Tool server {status.Name} did not start",
                firstLine.Length > 300 ? firstLine[..300] + "..." : firstLine,
                "Open Tools to see everything it printed, fix it or turn it off.",
                Action: new SetupAction("tab", "Tools", Tab: "tools"));
        }
    }

    private static SetupCheck NetworkCheck(HubInfo hub) =>
        hub.BackendOnLan
            ? new SetupCheck("network", "network", Warn, "Other computers on your network can use the fleet",
                "The backend answers on the network. There is no login: anyone who can reach it can read and change files and run commands on this computer through its tools.",
                "Keep this only on a network you trust, or reinstall without -ListenOnLan so it answers this computer only. See docs/security.md.")
            : new SetupCheck("network", "network", Ok, "Only this computer can use the fleet",
                "The backend answers on localhost only. Your other machines do not need to reach it: it reaches them.");
}
