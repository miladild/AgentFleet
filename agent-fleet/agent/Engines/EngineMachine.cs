namespace AgentFleet;

/// <summary>
/// One computer of the fleet. The config lists one entry per server address, so a computer with two engines has two entries;
/// here they are one, because an engine is installed on a computer.
/// </summary>
/// <param name="Name">The name of the entry that speaks for the computer.</param>
/// <param name="IsLocal">True for the computer the backend runs on.</param>
/// <param name="InstallsEnabled">Whether that entry allows installs.</param>
/// <param name="Workspace">The SSH workspace of that entry, or null.</param>
/// <param name="Nodes">Every entry of the computer that is not turned off.</param>
internal sealed record EngineMachine(
    string Name, bool IsLocal, bool InstallsEnabled, FleetWorkerWorkspaceConfig? Workspace, IReadOnlyList<FleetNodeConfig> Nodes)
{
    /// <summary>
    /// The computers in the config, in its order. An entry that allows installs speaks for its computer, then one with a
    /// workspace, then the first. A turned-off vision machine is left out: nothing contacts it.
    /// </summary>
    public static IReadOnlyList<EngineMachine> From(FleetConfig config, Func<Uri, bool> isThisMachine) =>
    [
        .. config.Nodes
            .Where(node => !(node.Vision && NodeVisionMode.Normalize(node.VisionMode) == NodeVisionMode.Off))
            .Select(node => (Node: node, Root: OllamaAddress.TryGetRoot(node.Url, out Uri root) ? root : null))
            .Where(entry => entry.Root is not null)
            .Select(entry => (entry.Node, Local: isThisMachine(entry.Root!), entry.Root!.Host))
            .GroupBy(entry => entry.Local ? string.Empty : entry.Host, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                FleetNodeConfig speaker = group.Select(entry => entry.Node)
                    .OrderByDescending(node => node.EngineInstall?.Enabled == true)
                    .ThenByDescending(node => node.Workspace is not null)
                    .First();
                return new EngineMachine(
                    speaker.Name, group.First().Local, speaker.EngineInstall?.Enabled == true, speaker.Workspace, [.. group.Select(entry => entry.Node)]);
            })
    ];
}

/// <summary>What one look at a computer found.</summary>
/// <param name="Machine">The computer.</param>
/// <param name="Os">windows, linux, macos or unknown.</param>
/// <param name="Facts">What the check script found, or null when it could not run.</param>
/// <param name="Problem">Why the check could not run, or null.</param>
/// <param name="Running">The engines that answer now, by id, with their version where they say it.</param>
/// <param name="JunieInstalled">For this computer: whether Junie Local's program is there. Null when not known.</param>
internal sealed record EngineMachineLook(
    EngineMachine Machine, string Os, EngineFacts? Facts, string? Problem, IReadOnlyDictionary<string, string?> Running, bool? JunieInstalled)
{
    /// <summary>Describes one engine on the computer for the API.</summary>
    public EngineReport Describe(string engine, string? cannotInstallHere)
    {
        FoundEngine? found = Facts?.Found.GetValueOrDefault(engine);
        string? fleetVersion = Facts?.FleetInstalled.GetValueOrDefault(engine);
        bool answers = Running.TryGetValue(engine, out string? runningVersion);
        bool isJunie = engine == NodeApi.Junie;
        bool looked = isJunie ? JunieInstalled is not null : Facts is not null;
        bool configured = Machine.Nodes.Any(node => string.Equals(IdOf(node), engine, StringComparison.Ordinal));

        // An engine the config uses but that was not found may be installed in a place the check does not know.
        string state = answers || found is not null || fleetVersion is not null || (isJunie && JunieInstalled == true) ? EngineReport.Installed
            : looked && !configured ? EngineReport.Absent
            : EngineReport.Unknown;

        bool installed = state == EngineReport.Installed;
        EngineFit fit = EngineFit.Check(engine, Facts, installed);
        bool fits = fit.Word is EngineFit.Fits or EngineFit.Warning;
        bool allowed = Machine.InstallsEnabled && !isJunie && cannotInstallHere is null;
        string? reason = isJunie ? fit.Reason
            : Problem
            ?? fit.Reason
            ?? (state == EngineReport.Unknown ? "The config uses this engine here, but it does not answer and was not found in its usual place." : cannotInstallHere);

        return new EngineReport(
            engine,
            NodeApi.LabelOf(engine),
            state,
            runningVersion ?? fleetVersion ?? found?.Version,
            fit.Word,
            reason,
            CanInstall: allowed && state == EngineReport.Absent && fits,
            CanUninstall: allowed && fleetVersion is not null,
            EngineCatalogue.ManualSteps(engine, Os, Facts?.Gpu));
    }

    /// <summary>The engine id of a config entry.</summary>
    public static string IdOf(FleetNodeConfig node) => string.IsNullOrWhiteSpace(node.Api) ? NodeApi.Ollama : node.Api.Trim().ToLowerInvariant();
}
