
namespace AgentFleet;

/// <summary>One download a release offers: its file name, its address and its SHA-256 when GitHub gave one.</summary>
internal sealed record OllamaAssetInfo(string Name, string Url, string? Sha256);

/// <summary>What the last "Check for updates" click found. Kept in memory only.</summary>
internal sealed record OllamaReleaseInfo(string Version, DateTimeOffset? PublishedAtUtc, DateTimeOffset CheckedAtUtc, IReadOnlyList<OllamaAssetInfo> Assets);

/// <summary>The download and the commands for a person who updates a machine by hand.</summary>
internal sealed record OllamaManualStep(string Platform, string Asset, string Url, string? Sha256, IReadOnlyList<string> Commands, string Note);

/// <summary>What the web UI shows for one Ollama address: what runs there, its version, and whether it can be updated from here, with the reason when it cannot.</summary>
internal sealed record OllamaMachineStatus(
    string Url,
    IReadOnlyList<string> Nodes,
    bool Answers,
    string? Version,
    string? Platform,
    string UpdateMethod,
    bool UpToDate,
    bool CanUpdate,
    string? BlockedReason,
    IReadOnlyList<OllamaManualStep> ManualSteps);

/// <summary>The answer to the versions request: every machine, the newest checked release, and whether a plan or an update is running.</summary>
internal sealed record OllamaVersionsReport(IReadOnlyList<OllamaMachineStatus> Machines, OllamaReleaseInfo? Latest, bool PlanRunning, bool UpdateRunning);

/// <summary>One update job as the web UI shows it: its machine, method, state, versions and any error.</summary>
internal sealed record OllamaUpdateStatus(
    string Id,
    string Url,
    IReadOnlyList<string> Nodes,
    string Method,
    string State,
    string Status,
    string? FromVersion,
    string TargetVersion,
    string? FinalVersion,
    string? Error,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? FinishedAtUtc);

/// <summary>How long each part of an update may take. Tests shorten them.</summary>
internal sealed record OllamaUpdateTimings(
    TimeSpan VersionPoll,
    TimeSpan LocalVersionWait,
    TimeSpan RemoteVersionWait,
    TimeSpan ServeGrace,
    TimeSpan DownloadLimit,
    TimeSpan InstallerLimit,
    TimeSpan RemoteStepLimit)
{
    /// <summary>The production timings: a version poll every two seconds, and limits from two minutes up to 45 minutes for a download.</summary>
    public static OllamaUpdateTimings Default { get; } = new(
        VersionPoll: TimeSpan.FromSeconds(2),
        LocalVersionWait: TimeSpan.FromMinutes(5),
        RemoteVersionWait: TimeSpan.FromMinutes(3),
        ServeGrace: TimeSpan.FromSeconds(30),
        DownloadLimit: TimeSpan.FromMinutes(45),
        InstallerLimit: TimeSpan.FromMinutes(10),
        RemoteStepLimit: TimeSpan.FromMinutes(2));
}
