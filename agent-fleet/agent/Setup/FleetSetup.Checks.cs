namespace AgentFleet;

/// <summary>
/// Turning what was found into the setup checklist: each check's status, its explanation and what the owner can do about it.
/// </summary>
internal sealed partial class FleetSetupService
{
    private IEnumerable<SetupCheck> NodeChecks(IEnumerable<NodeHealthSnapshot> snapshots, bool localOllamaUp, HubInfo hub)
    {
        foreach (NodeHealthSnapshot snapshot in snapshots)
        {
            if (probes.Fleet.TryGetNode(snapshot.Name, out FleetNodeDefinition? node))
            {
                yield return NodeCheck(node, snapshot, localOllamaUp, hub);
            }
        }
    }

    private static SetupCheck? DiskCheck(HardwareInfo hardware) =>
        hardware.FreeDiskGb is { } free && free < 15
            ? new SetupCheck("disk", "machines", free < 5 ? SetupCheckStatus.Fail : SetupCheckStatus.Warn,
                $"Only {free:0.#} GB free where Ollama keeps models",
                $"Models are several gigabytes each and are stored in {hardware.ModelsFolder}.",
                "Free up space on that drive, or move Ollama's models elsewhere by setting OLLAMA_MODELS to a folder on a bigger drive and restarting Ollama.")
            : null;

    private static SetupCheck OllamaCheck(bool up, string? version, bool anyLocal, string osFamily)
    {
        if (up)
        {
            return new SetupCheck("ollama", "machines", SetupCheckStatus.Ok, $"Ollama {version} is running on this computer".Replace("  ", " "),
                "It runs the models. The fleet talks to it on port 11434.");
        }

        string status = anyLocal ? SetupCheckStatus.Fail : SetupCheckStatus.Info;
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

    /// <summary>The setup check for one machine: ready, turned off, resting after a failure, model missing, or not reachable.</summary>
    internal static SetupCheck NodeCheck(FleetNodeDefinition node, NodeHealthSnapshot snapshot, bool localOllamaUp, HubInfo hub)
    {
        string where = IsLocal(node.OpenAiEndpoint) ? "this computer" : node.OpenAiEndpoint.Host;
        if (snapshot.TurnedOff)
        {
            return new SetupCheck($"node:{node.Name}", "machines", SetupCheckStatus.Info, $"{node.Name}: vision machine turned off",
                "It is not contacted and takes no graphics memory. Images are answered with a note saying so until it is turned on.");
        }

        if (snapshot.Ready)
        {
            return new SetupCheck($"node:{node.Name}", "machines", SetupCheckStatus.Ok, $"{node.Name}: {node.Model} is ready",
                $"On {where}.");
        }

        if (snapshot.Failure is "slow" or "request_failed")
        {
            return RestingAfterFailureCheck(node, snapshot, where);
        }

        // A server that answers but refuses the key is neither missing a model nor not answering: say what to do about the key.
        if (snapshot.Failure == "unauthorized")
        {
            return RefusedKeyCheck(node, where);
        }

        if (snapshot.Failure == "model_missing")
        {
            return ModelMissingCheck(node, where);
        }

        if (IsLocal(node.OpenAiEndpoint))
        {
            return LocalNotAnsweringCheck(node, localOllamaUp);
        }

        return UnreachableCheck(node, snapshot, hub, where);
    }

    private static SetupCheck RestingAfterFailureCheck(FleetNodeDefinition node, NodeHealthSnapshot snapshot, string where) =>
        new($"node:{node.Name}", "machines", SetupCheckStatus.Warn, $"{node.Name}: resting after a failed request",
            snapshot.Failure == "slow"
                ? $"A request to {node.Model} on {where} took longer than the time limit, so the fleet uses the fallback machine for ten minutes. " +
                  "Usually the model does not fit in that machine's graphics memory with the context it needed."
                : $"A request to {node.Model} on {where} failed, so the fleet uses the fallback machine for a minute.",
            "A smaller model, or a smaller contextLength for this machine, keeps it in graphics memory. The backend log says what happened.");

    private static SetupCheck RefusedKeyCheck(FleetNodeDefinition node, string where)
    {
        string engine = NodeApi.LabelOf(node.Api);
        return new SetupCheck($"node:{node.Name}", "machines", SetupCheckStatus.Fail, $"{node.Name}: {engine} on {where} refused the key",
            $"{engine} answers on {where}, but it asks for a key and the fleet has none it accepts.",
            node.HoldsOneModel ? NodeApi.KeyAdvice(node.Api) : "The fleet cannot send a key to this kind of server: give it an address that asks for none.");
    }

    private static SetupCheck ModelMissingCheck(FleetNodeDefinition node, string where)
    {
        // A server that holds one model has no download to offer: the model is whatever it lists.
        if (node.HoldsOneModel)
        {
            string engine = NodeApi.LabelOf(node.Api);
            return new SetupCheck($"node:{node.Name}", "machines", SetupCheckStatus.Fail, $"{node.Name}: {engine} does not list {node.Model}",
                $"{engine} answers on {where}, but the model this machine is set to is not one it serves.",
                "Pick the model it serves under Machines: the list there is read from the engine.");
        }

        double? size = ModelAdvisor.DownloadGb(node.Model);
        return new SetupCheck($"node:{node.Name}", "machines", SetupCheckStatus.Fail, $"{node.Name}: {node.Model} is not downloaded yet",
            $"Ollama answers on {where}, but this model is not there yet{(size is { } gb ? $" (about {gb:0.#} GB)" : string.Empty)}.",
            "Download it here, or pick a model that is already installed under Machines.",
            $"ollama pull {node.Model}",
            new SetupAction("pull", $"Download {node.Model}", node.OpenAiEndpoint.AbsoluteUri, node.Model));
    }

    private static SetupCheck LocalNotAnsweringCheck(FleetNodeDefinition node, bool localOllamaUp) =>
        node.HoldsOneModel
            ? new($"node:{node.Name}", "machines", SetupCheckStatus.Fail, $"{node.Name}: {NodeApi.LabelOf(node.Api)} on this computer is not answering",
                $"Nothing answered at {node.OpenAiEndpoint}.",
                $"Start {NodeApi.LabelOf(node.Api)}, or check the address under Machines: it must be the one {NodeApi.LabelOf(node.Api)} listens on.")
            : new($"node:{node.Name}", "machines", SetupCheckStatus.Fail, $"{node.Name}: Ollama on this computer is not answering",
                localOllamaUp ? $"Ollama runs, but not at {node.OpenAiEndpoint}." : "See the Ollama item above.",
                localOllamaUp ? "Check the address under Machines: it is normally http://127.0.0.1:11434/v1." : null);

    private static SetupCheck UnreachableCheck(FleetNodeDefinition node, NodeHealthSnapshot snapshot, HubInfo hub, string where)
    {
        string hubAddress = hub.Addresses.FirstOrDefault() ?? "<this computer's address>";
        return new SetupCheck($"node:{node.Name}", "machines", SetupCheckStatus.Fail, $"{node.Name}: cannot reach {where}",
            $"Nothing answered at {node.OpenAiEndpoint.Host}:{node.OpenAiEndpoint.Port} ({snapshot.Failure}). The computer may be off or asleep, " +
            "Ollama may not be listening on the network, or its firewall may not let this computer in.",
            $"On {where}: install Ollama, then run the worker setup from Agent Fleet's scripts folder, with this computer's address. " +
            "It makes Ollama listen on the network and lets only this computer through the firewall. The command below is for a Windows machine " +
            $"(PowerShell as administrator); on Linux: sudo bash scripts/setup-worker.sh --allow-from {hubAddress}. Machines, Add a machine, has the details.",
            $@".\scripts\Setup-Worker.ps1 -AllowFrom {hubAddress} -KeepAwake");
    }

    private async Task<SetupCheck?> TriageCheckAsync(FleetConfig config, CancellationToken cancellationToken)
    {
        if (config.Nodes.Count(node => !node.Vision) < 2 || probes.Fleet.Nodes.FirstOrDefault(node => node.Fallback) is not { } fallback)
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
            return new SetupCheck("triage", "machines", SetupCheckStatus.Ok, $"Routing model {config.TriageModel} is ready",
                $"It picks a machine for each message, on {fallback.Name}.");
        }

        double? size = ModelAdvisor.DownloadGb(config.TriageModel);
        return new SetupCheck("triage", "machines", SetupCheckStatus.Fail, $"Routing model {config.TriageModel} is not downloaded",
            $"With more than one machine, a small model on {fallback.Name} picks which one answers each message. Until it is there, everything goes to {fallback.Name}" +
            (size is { } gb ? $". It is about {gb:0.#} GB." : "."),
            "Download it, or pick another small model under Routing.",
            $"ollama pull {config.TriageModel}",
            new SetupAction("pull", $"Download {config.TriageModel}", fallback.OpenAiEndpoint.AbsoluteUri, config.TriageModel));
    }

    private async Task<SetupCheck?> SandboxCheckAsync(CancellationToken cancellationToken)
    {
        DockerSandboxOptions options = sandbox.Options;
        var setUp = new SetupAction("tab", "Sandbox settings", Tab: "sandbox");
        switch (options.Mode)
        {
            case SandboxMode.Off:
                return new SetupCheck("sandbox", "sandbox", SetupCheckStatus.Info, "The code sandbox is off",
                    "run_sandboxed_code, which runs snippets in a throwaway Docker container, is not offered. Everything else works.",
                    "Optional: install Docker here, or use Docker on another machine over SSH.", Action: setUp with { Label = "Set it up" });
            case SandboxMode.Local:
                SandboxProbe probe = await SandboxSetup.ProbeLocalDockerAsync(cancellationToken);
                return probe.Ok
                    ? new SetupCheck("sandbox", "sandbox", SetupCheckStatus.Ok, $"Code sandbox: Docker {probe.Detail} on this computer",
                        "Snippets run in a locked-down, throwaway container.", Action: setUp)
                    : new SetupCheck("sandbox", "sandbox", SetupCheckStatus.Warn, "Code sandbox: Docker is not ready", probe.Detail, probe.Hint, Action: setUp);
            default:
                return options.HostKey is null
                    ? new SetupCheck("sandbox", "sandbox", SetupCheckStatus.Warn, $"Code sandbox: Docker on {options.Host} over SSH",
                        "The fleet does not know that machine's identity yet, so it cannot tell it apart from an impostor.",
                        "Open Sandbox settings and press Test, then Save: the fleet remembers the machine's key and refuses a different one.", Action: setUp)
                    : new SetupCheck("sandbox", "sandbox", SetupCheckStatus.Ok, $"Code sandbox: Docker on {options.Host} over SSH",
                        $"As {options.User}, with a key. The machine's identity is remembered.", Action: setUp);
        }
    }

    private static IReadOnlyList<SetupCheck> ToolChecks(FleetConfig config)
    {
        var checks = new List<SetupCheck>();
        string os = HardwareProbe.OsFamily();

        if (config.IsToolEnabled("run_git_command") && QuickProcess.FindOnPath("git") is null)
        {
            checks.Add(GitMissingCheck(os));
        }

        HashSet<string> used = StdioCommandNames(config);
        if ((used.Contains("npx") || used.Contains("node")) && QuickProcess.FindOnPath("npx") is null)
        {
            checks.Add(NodeMissingCheck(os));
        }

        if ((used.Contains("uvx") || used.Contains("uv")) && QuickProcess.FindOnPath("uvx") is null)
        {
            checks.Add(UvMissingCheck(os));
        }

        if (used.Contains("docker") && QuickProcess.FindOnPath("docker") is null)
        {
            checks.Add(DockerMissingCheck());
        }

        return checks;
    }

    // The file names of the enabled stdio MCP servers' commands, so a server started with npx or docker can be spotted.
    private static HashSet<string> StdioCommandNames(FleetConfig config) =>
        config.McpServerMap.Values
            .Where(server => server.Enabled && server.Type == "stdio" && server.Command is not null)
            .Select(server => Path.GetFileNameWithoutExtension(server.Command!).ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);

    private static SetupCheck GitMissingCheck(string os) =>
        new("git", "tools", SetupCheckStatus.Warn, "git is not installed",
            "The run_git_command tool needs it.",
            "Install git, then restart the fleet so it sees it.",
            os switch { "windows" => "winget install Git.Git", "macos" => "xcode-select --install", _ => "sudo apt install git" });

    private static SetupCheck NodeMissingCheck(string os) =>
        new("npx", "tools", SetupCheckStatus.Fail, "Node.js is not on the backend's PATH",
            "An MCP server you added starts with npx, which comes with Node.js.",
            "Install Node.js 20 or newer (https://nodejs.org). If it is installed, the backend's account cannot see it: restart the fleet after installing.",
            os == "windows" ? "winget install OpenJS.NodeJS.LTS" : null);

    private static SetupCheck UvMissingCheck(string os) =>
        new("uvx", "tools", SetupCheckStatus.Fail, "uv is not installed",
            "An MCP server you added starts with uvx, which comes with uv (a Python tool runner).",
            "Install uv, then restart the fleet so it sees it.",
            os == "windows" ? "winget install astral-sh.uv" : "curl -LsSf https://astral.sh/uv/install.sh | sh");

    private static SetupCheck DockerMissingCheck() =>
        new("docker-mcp", "tools", SetupCheckStatus.Fail, "Docker is not installed",
            "An MCP server you added starts with docker.", "Install Docker Desktop (Windows, macOS) or Docker Engine (Linux).");

    private static IEnumerable<SetupCheck> McpChecks(IReadOnlyList<McpServerStatus> statuses)
    {
        foreach (McpServerStatus status in statuses.Where(status => status.Enabled && !status.Connected))
        {
            string firstLine = (status.Error ?? "It did not start.").Split('\n')[0];
            yield return new SetupCheck($"mcp:{status.Name}", "tools", SetupCheckStatus.Fail, $"Tool server {status.Name} did not start",
                firstLine.Length > 300 ? firstLine[..300] + "..." : firstLine,
                "Open Tools to see everything it printed, fix it or turn it off.",
                Action: new SetupAction("tab", "Tools", Tab: "tools"));
        }
    }

    private static SetupCheck NetworkCheck(HubInfo hub) =>
        hub.BackendOnLan
            ? new SetupCheck("network", "network", SetupCheckStatus.Warn, "Other computers on your network can use the fleet",
                "The backend answers on the network. There is no login: anyone who can reach it can read and change files and run commands on this computer through its tools.",
                "Keep this only on a network you trust, or reinstall without -ListenOnLan so it answers this computer only. See docs/security.md.")
            : new SetupCheck("network", "network", SetupCheckStatus.Ok, "Only this computer can use the fleet",
                "The backend answers on localhost only. Your other machines do not need to reach it: it reaches them.");
}
