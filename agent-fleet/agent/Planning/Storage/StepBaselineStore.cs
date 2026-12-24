using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

/// <summary>
/// Step baselines on disk, beside the plans: <c>step-baselines/&lt;planId&gt;/&lt;stepId&gt;/</c> holds <c>baseline.json</c>, the
/// content of the work files as <c>blobs/&lt;SHA-256&gt;</c>, and <c>stopped.json</c>, the mark the runner leaves when a step stops, and
/// <c>tests-before.json</c>, the tests the step's check named before its changes.
/// Knows nothing about the runner. Every method reports failure instead of throwing. A path read back from a stored file is
/// untrusted: it is checked against the project folder, and is refused when it is not relative, has a ".." or "." part, names a
/// drive or a stream, or passes through a link.
/// The parts are split by concern: this file holds the stored shapes and the public folder operations, <c>StepBaselineStore.Read.cs</c>
/// reads a baseline, <c>StepBaselineStore.Write.cs</c> saves one, <c>StepBaselineStore.StopMarks.cs</c> holds the stop marks, <c>StepBaselineStore.Tests.cs</c> the tests, and
/// <c>StepBaselinePaths</c> and <c>StepBaselineFiles</c> hold the path rules and the atomic file writes.
/// </summary>
internal sealed partial class StepBaselineStore(string plansDirectory, ILogger logger)
{
    private const int CurrentVersion = 1;
    private const string FolderName = "step-baselines";
    private const string BaselineFile = "baseline.json";
    private const string StopMarkFile = "stopped.json";
    private const string InvalidIdsReason = "the plan or step id is not valid";
    private const string OutsideReason = "a stored path leaves the project folder or passes through a link";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly object _lock = new();
    private readonly string _directory = Path.GetFullPath(Path.Combine(plansDirectory, FolderName));
    private readonly ILogger _logger = logger;

    private sealed record StoredVersion(int Version);

    private sealed record StoredBaseline(
        int Version,
        DateTimeOffset TakenUtc,
        string? StepFingerprint,
        List<string>? FilesAtStart,
        Dictionary<string, string>? ContentAtStart,
        List<string>? FilesToCreate,
        StoredWork? Work);

    private sealed record StoredWork(
        string? Head,
        Dictionary<string, string>? Files,
        List<string>? Untracked,
        List<string>? Deleted,
        List<string>? Uncaptured);

    private sealed record StoredStopMark(int Version, DateTimeOffset AtUtc, [property: JsonPropertyName("projectFingerprint")] string? Fingerprint);

    /// <summary>
    /// True when a baseline file is on disk for the step, even a damaged one. A stop mark alone does not count, and the check never throws.
    /// </summary>
    internal bool HasBaseline(string planId, int stepId)
    {
        if (!ValidIds(planId, stepId))
        {
            return false;
        }

        try
        {
            return File.Exists(Path.Combine(StepFolder(planId, stepId), BaselineFile));
        }
        catch (Exception exception) when (FileErrors.IsExpectedOrArgument(exception))
        {
            return false;
        }
    }

    /// <summary>Removes one step's folder: its baseline, blobs and stop mark. A failure is logged and the next sweep retries it.</summary>
    internal void Delete(string planId, int stepId)
    {
        if (ValidIds(planId, stepId))
        {
            DeleteFolder(StepFolder(planId, stepId));
        }
    }

    /// <summary>Removes every step folder of one plan.</summary>
    internal void DeletePlan(string planId)
    {
        if (PlanId.IsValid(planId))
        {
            DeleteFolder(PlanFolder(planId));
        }
    }

    /// <summary>The plan ids that have a folder here.</summary>
    internal IEnumerable<string> PlanIds() => [.. Children(_directory).Where(PlanId.IsValid)];

    /// <summary>The step ids that have a folder for a plan, in order.</summary>
    internal IEnumerable<int> StepIds(string planId)
    {
        if (!PlanId.IsValid(planId))
        {
            return [];
        }

        return [.. Children(PlanFolder(planId))
            .Select(name => int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int step) &&
                            step >= 1 && step.ToString(CultureInfo.InvariantCulture) == name ? step : 0)
            .Where(step => step > 0)
            .Order()];
    }

    private static bool ValidIds(string planId, int stepId) => PlanId.IsValid(planId) && stepId >= 1;

    private string PlanFolder(string planId) => Path.Combine(_directory, planId);

    private string StepFolder(string planId, int stepId) => Path.Combine(PlanFolder(planId), stepId.ToString(CultureInfo.InvariantCulture));

    private void DeleteFolder(string folder)
    {
        lock (_lock)
        {
            try
            {
                if (Directory.Exists(folder) && !LinkedPaths.HasLinkedPathComponent(_directory, folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                _logger.LogWarning(exception, "A step baseline folder could not be deleted; the next sweep retries it.");
            }
        }
    }

    private static IReadOnlyList<string> Children(string folder)
    {
        try
        {
            return Directory.Exists(folder)
                ? Directory.EnumerateDirectories(folder).Select(path => Path.GetFileName(path)).OfType<string>().ToList()
                : [];
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return [];
        }
    }
}
