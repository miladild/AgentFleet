
namespace AgentFleet;

/// <summary>
/// Describes each machine for the web UI: its version, which update methods are possible, and the steps to do the
/// update by hand.
/// </summary>
internal sealed partial class OllamaUpdateService
{
    private OllamaMachineStatus Describe(Endpoint endpoint, string? version, OllamaRelease? release, bool planRunning)
    {
        FleetNodeConfig? updatable = endpoint.Updatable;
        string method = updatable?.OllamaUpdate?.EffectiveMethod ?? FleetOllamaUpdateConfig.None;
        string? platform = PlatformOf(endpoint, method);
        bool answers = version is not null;
        bool older = OllamaVersion.IsOlder(version, release?.Version);
        bool upToDate = release is not null && answers && OllamaVersion.TryParse(version, out OllamaVersion current) &&
            OllamaVersion.TryParse(release.Version, out OllamaVersion latest) && current.CompareTo(latest) >= 0;

        string? blocked = release is null ? "Check for updates first."
            : !answers ? "This machine does not answer, so its version is unknown."
            : upToDate ? "Already up to date."
            : !older ? "Its version could not be compared with the release."
            : MethodBlockedReason(endpoint, method, release, planRunning);

        bool manual = release is not null && answers && older && method == FleetOllamaUpdateConfig.None;
        return new OllamaMachineStatus(
            endpoint.Root.AbsoluteUri,
            endpoint.Nodes.Select(node => node.Name).ToList(),
            answers,
            version,
            platform,
            method,
            upToDate,
            blocked is null,
            blocked,
            manual ? ManualSteps(release!, platform) : []);
    }

    /// <summary>Why the machine cannot be updated with its configured method, or null when it can.</summary>
    private string? MethodBlockedReason(Endpoint endpoint, string method, OllamaRelease release, bool planRunning)
    {
        bool local = method == FleetOllamaUpdateConfig.Local;
        if (method == FleetOllamaUpdateConfig.None)
        {
            return "No update method is configured for this machine. Use the manual steps below.";
        }

        if (local && !_isThisMachine(endpoint.Root))
        {
            return "The method \"local\" only works for the machine the fleet runs on.";
        }

        if (local && !_host.IsWindows)
        {
            return "Updating this machine from here is supported on Windows only. Use the manual steps below.";
        }

        if (local && _host.IsWindowsService)
        {
            return "The fleet runs as a Windows service, so it cannot run Ollama's installer for your account.";
        }

        if (release.Asset(local ? OllamaUpdateAssets.WindowsInstaller : OllamaUpdateAssets.LinuxAmd64) is not { Digest: not null })
        {
            return "The release lists no SHA-256 for this machine's file, so it cannot be verified.";
        }

        if (planRunning)
        {
            return PlanRunningMessage;
        }

        return IsUpdating ? UpdateRunningMessage : null;
    }

    private string? PlatformOf(Endpoint endpoint, string method)
    {
        if (method == FleetOllamaUpdateConfig.SshLinux)
        {
            return "linux";
        }

        if (endpoint.Nodes.Select(node => node.Workspace?.Platform).FirstOrDefault(platform => platform is "linux" or "windows") is { } known)
        {
            return known;
        }

        if (_isThisMachine(endpoint.Root))
        {
            return OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : null;
        }

        return null;
    }

    /// <summary>The verified download, its SHA-256 and the install commands for the machine's platform, or for every platform when it is not known.</summary>
    internal static IReadOnlyList<OllamaManualStep> ManualSteps(OllamaRelease release, string? platform)
    {
        List<OllamaManualStep> steps = [];
        void Add(string name, string asset, Func<Uri, string?, IReadOnlyList<string>> commands, string note)
        {
            if (platform is not null && platform != name)
            {
                return;
            }

            if (!OllamaUpdateAssets.TryDownloadUrl(release.Version, asset, out Uri url))
            {
                return;
            }

            string? sha = release.Asset(asset)?.Digest is { } digest ? OllamaUpdateAssets.Hex(digest) : null;
            steps.Add(new OllamaManualStep(name, asset, url.AbsoluteUri, sha, commands(url, sha), note));
        }

        Add("windows", OllamaUpdateAssets.WindowsInstaller,
            (_, _) => [$".\\{OllamaUpdateAssets.WindowsInstaller} /SILENT /NORESTART"],
            "Compare the SHA-256 of the download before running it (Get-FileHash).");
        Add("linux", OllamaUpdateAssets.LinuxAmd64,
            (url, sha) => OllamaLinuxUpdate.ManualCommands(url, sha),
            "Needs curl, zstd and sudo.");
        Add("macos", OllamaUpdateAssets.MacApp,
            (_, _) => [],
            "Open the download and move Ollama to Applications, replacing the old one. Compare the SHA-256 first (shasum -a 256).");
        return steps;
    }

    private static OllamaReleaseInfo ToInfo(OllamaRelease release, DateTimeOffset checkedAt) =>
        new(
            release.Version,
            release.PublishedAtUtc,
            checkedAt,
            OllamaUpdateAssets.Allowed
                .Select(name => (Name: name, Asset: release.Asset(name)))
                .Where(entry => entry.Asset is not null && OllamaUpdateAssets.TryDownloadUrl(release.Version, entry.Name, out _))
                .Select(entry =>
                {
                    OllamaUpdateAssets.TryDownloadUrl(release.Version, entry.Name, out Uri url);
                    return new OllamaAssetInfo(entry.Name, url.AbsoluteUri, entry.Asset!.Digest is { } digest ? OllamaUpdateAssets.Hex(digest) : null);
                })
                .ToList());
}
