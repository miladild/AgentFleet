using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

// Describing each machine for the web UI: its version, what can be done, and the steps to do it by hand.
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

        string? blocked = null;
        if (release is null)
        {
            blocked = "Check for updates first.";
        }
        else if (!answers)
        {
            blocked = "This machine does not answer, so its version is unknown.";
        }
        else if (upToDate)
        {
            blocked = "Already up to date.";
        }
        else if (!older)
        {
            blocked = "Its version could not be compared with the release.";
        }
        else if (method == FleetOllamaUpdateConfig.None)
        {
            blocked = "No update method is configured for this machine. Use the manual steps below.";
        }
        else if (method == FleetOllamaUpdateConfig.Local && !_isThisMachine(endpoint.Root))
        {
            blocked = "The method \"local\" only works for the machine the fleet runs on.";
        }
        else if (method == FleetOllamaUpdateConfig.Local && !_host.IsWindows)
        {
            blocked = "Updating this machine from here is supported on Windows only. Use the manual steps below.";
        }
        else if (method == FleetOllamaUpdateConfig.Local && _host.IsWindowsService)
        {
            blocked = "The fleet runs as a Windows service, so it cannot run Ollama's installer for your account.";
        }
        else if (release.Asset(method == FleetOllamaUpdateConfig.Local ? OllamaUpdateAssets.WindowsInstaller : OllamaUpdateAssets.LinuxAmd64) is not { Digest: not null })
        {
            blocked = "The release lists no SHA-256 for this machine's file, so it cannot be verified.";
        }
        else if (planRunning)
        {
            blocked = PlanRunningMessage;
        }
        else if (IsUpdating)
        {
            blocked = UpdateRunningMessage;
        }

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
