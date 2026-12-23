namespace AgentFleet;

/// <summary>Looks at the machines: read-only, at most every half minute, and never longer than the look limit for one machine.</summary>
internal sealed partial class EngineInstallService
{
    private Task<EngineMachineLook[]> LooksAsync()
    {
        FleetConfig current = config();
        DateTimeOffset now = _clock.GetUtcNow();
        lock (_gate)
        {
            if (_lastLook is { } last && ReferenceEquals(last.Config, current) && now - last.At < LookKept)
            {
                return last.Looks;
            }

            Task<EngineMachineLook[]> looks = Task.WhenAll(EngineMachine.From(current, _isThisMachine).Select(machine => Task.Run(() => LookAsync(machine))));
            _lastLook = (current, now, looks);
            return looks;
        }
    }

    // Never throws: a machine that cannot be checked is reported with the reason.
    private async Task<EngineMachineLook> LookAsync(EngineMachine machine)
    {
        using var limit = new CancellationTokenSource(LookLimit);
        Task<IReadOnlyDictionary<string, string?>> running = RunningEnginesAsync(machine, limit.Token);
        bool? junie = machine.IsLocal ? JunieLauncher.InstallRoot() is { } root && JunieLauncher.FindProgram(root) is not null : null;
        string? platform = PlatformOf(machine);
        EngineFacts? facts = null;
        string? problem = null;
        if (platform is not ("windows" or "linux"))
        {
            problem = machine.IsLocal
                ? "The fleet installs engines only on 64-bit Intel or AMD computers with Windows or Linux."
                : "This machine has no SSH workspace in the config, so the fleet cannot look at it or install anything there.";
        }
        else
        {
            try
            {
                // Disposing an SSH connection that hangs can take long, so the wait ends with the limit whatever the connection does.
                facts = await ReadFactsAsync(machine, platform, limit.Token).WaitAsync(limit.Token);
            }
            catch (Exception exception)
            {
                logger.LogWarning("The engines on {Machine} could not be checked: {Reason}", machine.Name, exception.Message);
                problem = machine.IsLocal
                    ? "This computer could not be checked. The backend's log has the reason."
                    : "The machine could not be checked over its SSH workspace. The backend's log has the reason.";
            }
        }

        return new EngineMachineLook(machine, platform ?? "unknown", facts, problem, await running, junie);
    }

    private async Task<EngineFacts> ReadFactsAsync(EngineMachine machine, string platform, CancellationToken cancellationToken)
    {
        using IEngineShell shell = await OpenAsync(machine, cancellationToken);
        return await ReadFactsAsync(shell, platform, cancellationToken);
    }

    private static async Task<EngineFacts> ReadFactsAsync(IEngineShell shell, string platform, CancellationToken cancellationToken)
    {
        bool windows = platform == "windows";
        RemoteResult result = await shell.RunAsync(EngineScripts.For(windows).Facts(), LookLimit, cancellationToken);
        return result.ExitCode == 0
            ? EngineFacts.Parse(windows, result.Output)
            : throw new EngineInstallException($"The check of the machine failed: {LastLine(result)}");
    }

    private Task<IEngineShell> OpenAsync(EngineMachine machine, CancellationToken cancellationToken) => machine.IsLocal
        ? Task.FromResult(seams.Shells.OpenLocal())
        : seams.Shells.OpenRemoteAsync(machine.Name, machine.Workspace!, cancellationToken);

    private static string? PlatformOf(EngineMachine machine) => machine.IsLocal
        ? HardwareProbe.OsFamily()
        : machine.Workspace is { } workspace ? WorkerPathRules.IsWindowsPlatform(workspace.Platform) ? "windows" : "linux" : null;

    // Ollama says its version when asked. Of the other engines only the last health check is read.
    private async Task<IReadOnlyDictionary<string, string?>> RunningEnginesAsync(EngineMachine machine, CancellationToken cancellationToken)
    {
        var running = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (FleetNodeConfig node in machine.Nodes)
        {
            string engine = EngineMachineLook.IdOf(node);
            if (engine != NodeApi.Ollama)
            {
                if (seams.Answers(node.Name))
                {
                    running[engine] = null;
                }
            }
            else if (!running.ContainsKey(engine) && OllamaAddress.TryGetRoot(node.Url, out Uri root) && await OllamaVersionAsync(root, cancellationToken) is { } version)
            {
                running[engine] = version;
            }
        }

        return running;
    }

    private async Task<string?> OllamaVersionAsync(Uri root, CancellationToken cancellationToken)
    {
        try
        {
            return await seams.OllamaVersions.GetVersionAsync(root, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            return null;
        }
    }

    private static string LastLine(RemoteResult result) => result.ExitCode == -1 && result.Output.Length == 0
        ? "it did not finish in time"
        : TextClip.Cut((result.Output.Length > 0 ? result.Output : result.Error).Split('\n')[^1].Trim(), 400);
}
