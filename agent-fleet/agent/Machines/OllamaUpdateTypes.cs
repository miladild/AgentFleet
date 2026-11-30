using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

internal sealed record OllamaAssetInfo(string Name, string Url, string? Sha256);

/// <summary>What the last "Check for updates" click found. Kept in memory only.</summary>
internal sealed record OllamaReleaseInfo(string Version, DateTimeOffset? PublishedAtUtc, DateTimeOffset CheckedAtUtc, IReadOnlyList<OllamaAssetInfo> Assets);

/// <summary>The download and the commands for a person who updates a machine by hand.</summary>
internal sealed record OllamaManualStep(string Platform, string Asset, string Url, string? Sha256, IReadOnlyList<string> Commands, string Note);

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

internal sealed record OllamaVersionsReport(IReadOnlyList<OllamaMachineStatus> Machines, OllamaReleaseInfo? Latest, bool PlanRunning, bool UpdateRunning);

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
    public static OllamaUpdateTimings Default { get; } = new(
        VersionPoll: TimeSpan.FromSeconds(2),
        LocalVersionWait: TimeSpan.FromMinutes(5),
        RemoteVersionWait: TimeSpan.FromMinutes(3),
        ServeGrace: TimeSpan.FromSeconds(30),
        DownloadLimit: TimeSpan.FromMinutes(45),
        InstallerLimit: TimeSpan.FromMinutes(10),
        RemoteStepLimit: TimeSpan.FromMinutes(2));
}
