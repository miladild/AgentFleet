using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

/// <summary>
/// Step baselines on disk, beside the plans: <c>step-baselines/&lt;planId&gt;/&lt;stepId&gt;/</c> holds <c>baseline.json</c>, the
/// content of the work files as <c>blobs/&lt;SHA-256&gt;</c>, and <c>stopped.json</c>, the mark the runner leaves when a step stops.
/// Knows nothing about the runner. Every method reports failure instead of throwing. A path read back from a stored file is
/// untrusted: it is checked against the project folder, and is refused when it is not relative, has a ".." or "." part, names a
/// drive or a stream, or passes through a link.
/// </summary>
internal sealed class StepBaselineStore(string plansDirectory, ILogger logger)
{
    private const int CurrentVersion = 1;
    private const string FolderName = "step-baselines";
    private const string BaselineFile = "baseline.json";
    private const string StopMarkFile = "stopped.json";
    private const string BlobsFolder = "blobs";
    private const string InvalidIdsReason = "the plan or step id is not valid";
    private const string OutsideReason = "a stored path leaves the project folder or passes through a link";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly object _lock = new();
    private readonly string _directory = Path.GetFullPath(Path.Combine(plansDirectory, FolderName));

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

    private sealed record StoredStopMark(int Version, DateTimeOffset AtUtc, string? ProjectFingerprint);

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// The baseline stored for a step, or null with <paramref name="whyNot"/> saying why. A missing, damaged, unknown-version or
    /// mismatched file reads as absent, and so does a file whose stored paths or blob names are not what they must be. A blob that is
    /// missing or whose bytes no longer hash to its name moves its path to Uncaptured; the rest is kept.
    /// </summary>
    internal StepBaseline? Load(string planId, int stepId, string projectRoot, string stepFingerprint, out string? whyNot)
    {
        whyNot = null;
        if (!ValidIds(planId, stepId))
        {
            whyNot = InvalidIdsReason;
            return null;
        }

        if (FullRoot(projectRoot) is not { } root)
        {
            whyNot = "the project folder is not valid";
            return null;
        }

        string folder = StepFolder(planId, stepId);
        string path = Path.Combine(folder, BaselineFile);
        try
        {
            lock (_lock)
            {
                if (!File.Exists(path))
                {
                    whyNot = "no baseline is stored for this step";
                    return null;
                }

                if (LinkedPaths.HasLinkedPathComponent(_directory, path))
                {
                    whyNot = "the stored baseline is behind a link";
                    return null;
                }

                string text = File.ReadAllText(path);
                if ((JsonSerializer.Deserialize<StoredVersion>(text, Options)?.Version ?? 0) != CurrentVersion)
                {
                    whyNot = $"the stored baseline has an unknown version, and only version {CurrentVersion} is read";
                    return null;
                }

                StoredBaseline? stored = JsonSerializer.Deserialize<StoredBaseline>(text, Options);
                if (stored?.StepFingerprint is not { } storedFingerprint)
                {
                    whyNot = "the stored baseline is unreadable";
                    return null;
                }

                if (storedFingerprint != stepFingerprint)
                {
                    whyNot = "the step's files changed after the baseline was taken";
                    return null;
                }

                var filesAtStart = new HashSet<string>(PathComparer);
                if (!TryResolveAll(root, stored.FilesAtStart, filesAtStart))
                {
                    whyNot = OutsideReason;
                    return null;
                }

                var contentAtStart = new Dictionary<string, string>(PathComparer);
                foreach ((string relative, string content) in stored.ContentAtStart ?? new Dictionary<string, string>())
                {
                    if (!TryResolveInside(root, relative, out string full))
                    {
                        whyNot = OutsideReason;
                        return null;
                    }

                    contentAtStart[full] = content;
                }

                var filesToCreate = new List<string>();
                if (!TryResolveAll(root, stored.FilesToCreate, filesToCreate))
                {
                    whyNot = OutsideReason;
                    return null;
                }

                PlanTools.WorkSnapshot? work = null;
                if (stored.Work is { } storedWork)
                {
                    if (storedWork.Head is not { Length: > 0 } head)
                    {
                        whyNot = "the stored baseline is unreadable";
                        return null;
                    }

                    var files = new Dictionary<string, byte[]>(PathComparer);
                    var untracked = new HashSet<string>(PathComparer);
                    var deleted = new HashSet<string>(PathComparer);
                    var uncaptured = new HashSet<string>(PathComparer);
                    foreach ((string relative, string sha) in storedWork.Files ?? new Dictionary<string, string>())
                    {
                        if (!TryResolveInside(root, relative, out string full))
                        {
                            whyNot = OutsideReason;
                            return null;
                        }

                        if (!IsSha256Hex(sha))
                        {
                            whyNot = "a stored blob name is not a SHA-256 value";
                            return null;
                        }

                        if (ReadBlob(folder, sha) is { } bytes)
                        {
                            files[full] = bytes;
                        }
                        else
                        {
                            uncaptured.Add(full);
                        }
                    }

                    if (!TryResolveAll(root, storedWork.Untracked, untracked) ||
                        !TryResolveAll(root, storedWork.Deleted, deleted) ||
                        !TryResolveAll(root, storedWork.Uncaptured, uncaptured))
                    {
                        whyNot = OutsideReason;
                        return null;
                    }

                    work = new PlanTools.WorkSnapshot(head, files, untracked, deleted, uncaptured);
                }

                return new StepBaseline(storedFingerprint, stored.TakenUtc, filesAtStart, contentAtStart, filesToCreate, work);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException
                                              or NotSupportedException)
        {
            whyNot = "the stored baseline could not be read";
            return null;
        }
    }

    /// <summary>
    /// Stores a step's baseline. Returns false, and stores nothing, when a baseline is already on disk (the first one stays; a retake
    /// deletes the step's folder first), when a path is outside the project folder, or when the write fails.
    /// </summary>
    internal bool Save(string planId, int stepId, string projectRoot, StepBaseline baseline)
    {
        if (!ValidIds(planId, stepId) || FullRoot(projectRoot) is not { } root)
        {
            return false;
        }

        string folder = StepFolder(planId, stepId);
        string path = Path.Combine(folder, BaselineFile);
        try
        {
            lock (_lock)
            {
                if (File.Exists(path))
                {
                    return false;
                }

                // Every path is converted before anything is written, so a refused baseline leaves no blob behind.
                if (!TryRelativeAll(root, baseline.FilesAtStart, out List<string>? filesAtStart) ||
                    !TryRelativeAll(root, baseline.FilesToCreate, out List<string>? filesToCreate) ||
                    !TryRelativeDictionary(root, baseline.ContentAtStart, out Dictionary<string, string>? contentAtStart))
                {
                    logger.LogWarning("A step baseline was not saved because a path is outside the project folder.");
                    return false;
                }

                StoredWork? storedWork = null;
                var blobs = new List<(string Sha, byte[] Bytes)>();
                if (baseline.Work is { } work)
                {
                    var files = new Dictionary<string, string>();
                    foreach ((string full, byte[] bytes) in work.Files)
                    {
                        if (!TryRelative(root, full, out string relative))
                        {
                            logger.LogWarning("A step baseline was not saved because a changed file is outside the project folder.");
                            return false;
                        }

                        string sha = Convert.ToHexString(SHA256.HashData(bytes));
                        files[relative] = sha;
                        blobs.Add((sha, bytes));
                    }

                    if (!TryRelativeAll(root, work.Untracked, out List<string>? untracked) ||
                        !TryRelativeAll(root, work.Deleted, out List<string>? deleted) ||
                        !TryRelativeAll(root, work.Uncaptured, out List<string>? uncaptured))
                    {
                        logger.LogWarning("A step baseline was not saved because a work path is outside the project folder.");
                        return false;
                    }

                    storedWork = new StoredWork(work.Head, files, untracked, deleted, uncaptured);
                }

                // Each stored path must read back: a path that a load would refuse (for example one through a link) is not saved.
                if (!AllReadBack(root, filesAtStart) || !AllReadBack(root, filesToCreate) ||
                    !AllReadBack(root, contentAtStart?.Keys) ||
                    (storedWork is not null && (!AllReadBack(root, storedWork.Files?.Keys) || !AllReadBack(root, storedWork.Untracked) ||
                        !AllReadBack(root, storedWork.Deleted) || !AllReadBack(root, storedWork.Uncaptured))))
                {
                    logger.LogWarning("A step baseline was not saved because a path passes through a link.");
                    return false;
                }

                if (LinkedPaths.HasLinkedPathComponent(_directory, path) || Directory.Exists(path))
                {
                    return false;
                }

                Directory.CreateDirectory(folder);
                foreach ((string sha, byte[] bytes) in blobs)
                {
                    WriteAtomically(Path.Combine(folder, BlobsFolder, sha), bytes);
                }

                var stored = new StoredBaseline(
                    CurrentVersion,
                    baseline.TakenUtc,
                    baseline.StepFingerprint,
                    filesAtStart,
                    contentAtStart,
                    filesToCreate,
                    storedWork);
                WriteAtomically(path, JsonSerializer.SerializeToUtf8Bytes(stored, Options));
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger.LogWarning(exception, "A step baseline could not be saved for plan {PlanId} step {StepId}.", planId, stepId);
            return false;
        }
    }

    /// <summary>
    /// Records that a step stopped, with the project's fingerprint at that moment (null when it could not be computed).
    /// </summary>
    internal bool SaveStopMark(string planId, int stepId, string? projectFingerprint)
    {
        if (!ValidIds(planId, stepId))
        {
            return false;
        }

        string folder = StepFolder(planId, stepId);
        string path = Path.Combine(folder, StopMarkFile);
        try
        {
            lock (_lock)
            {
                if (LinkedPaths.HasLinkedPathComponent(_directory, path))
                {
                    return false;
                }

                Directory.CreateDirectory(folder);
                WriteAtomically(path, JsonSerializer.SerializeToUtf8Bytes(
                    new StoredStopMark(CurrentVersion, DateTimeOffset.UtcNow, projectFingerprint), Options));
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            logger.LogWarning(exception, "A step stop mark could not be saved for plan {PlanId} step {StepId}.", planId, stepId);
            return false;
        }
    }

    /// <summary>
    /// Reads and deletes a step's stop mark. Returns null when there is none, the stored fingerprint when there is one, and the empty
    /// string when the mark is damaged, names no fingerprint, or cannot be deleted. The empty string never equals a fingerprint, so
    /// the caller treats the project as changed.
    /// </summary>
    internal string? TakeStopMark(string planId, int stepId)
    {
        if (!ValidIds(planId, stepId))
        {
            return null;
        }

        string path = Path.Combine(StepFolder(planId, stepId), StopMarkFile);
        lock (_lock)
        {
            if (!File.Exists(path))
            {
                return null;
            }

            string value = string.Empty;
            try
            {
                if (!LinkedPaths.HasLinkedPathComponent(_directory, path))
                {
                    StoredStopMark? mark = JsonSerializer.Deserialize<StoredStopMark>(File.ReadAllText(path), Options);
                    if (mark is { Version: CurrentVersion, ProjectFingerprint: { } fingerprint })
                    {
                        value = fingerprint;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException
                                                  or NotSupportedException)
            {
                value = string.Empty;
            }

            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "A step stop mark could not be deleted for plan {PlanId} step {StepId}.", planId, stepId);
                return string.Empty;
            }

            return value;
        }
    }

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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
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
        if (FleetPlanStore.IsValidId(planId))
        {
            DeleteFolder(PlanFolder(planId));
        }
    }

    /// <summary>The plan ids that have a folder here.</summary>
    internal IEnumerable<string> PlanIds() => Children(_directory).Where(FleetPlanStore.IsValidId).ToList();

    /// <summary>The step ids that have a folder for a plan, in order.</summary>
    internal IEnumerable<int> StepIds(string planId)
    {
        if (!FleetPlanStore.IsValidId(planId))
        {
            return [];
        }

        return Children(PlanFolder(planId))
            .Select(name => int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int step) &&
                            step >= 1 && step.ToString(CultureInfo.InvariantCulture) == name ? step : 0)
            .Where(step => step > 0)
            .Order()
            .ToList();
    }

    private static bool ValidIds(string planId, int stepId) => FleetPlanStore.IsValidId(planId) && stepId >= 1;

    private static string? FullRoot(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
        {
            return null;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private string PlanFolder(string planId) => Path.Combine(_directory, planId);

    private string StepFolder(string planId, int stepId) => Path.Combine(PlanFolder(planId), stepId.ToString(CultureInfo.InvariantCulture));

    private static bool IsSha256Hex(string value) =>
        value.Length == 64 && value.All(character => character is >= '0' and <= '9' or >= 'A' and <= 'F');

    private static bool IsInside(string root, string candidate)
    {
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string prefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        return candidate.Length > prefix.Length && candidate.StartsWith(prefix, comparison);
    }

    // The full path of a relative path read from disk, or false. Accepts '/' and '\' as separators and nothing else special.
    private static bool TryResolveInside(string root, string relative, out string full)
    {
        full = string.Empty;
        if (string.IsNullOrEmpty(relative) || relative.Any(char.IsControl) || relative.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0 ||
            relative.StartsWith('/') || relative.StartsWith('\\') || Path.IsPathRooted(relative))
        {
            return false;
        }

        string[] parts = relative.Split(['/', '\\']);
        if (parts.Any(part => part is "" or "." or ".."))
        {
            return false;
        }

        try
        {
            string candidate = Path.GetFullPath(Path.Combine(root, string.Join(Path.DirectorySeparatorChar, parts)));
            if (!IsInside(root, candidate) || LinkedPaths.HasLinkedPathComponent(root, candidate))
            {
                return false;
            }

            full = candidate;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool TryResolveAll(string root, IEnumerable<string>? relatives, ICollection<string> into)
    {
        foreach (string relative in relatives ?? Enumerable.Empty<string>())
        {
            if (!TryResolveInside(root, relative, out string full))
            {
                return false;
            }

            into.Add(full);
        }

        return true;
    }

    // The stored form of a full path inside the project: '/' separators, relative to the project folder.
    private static bool TryRelative(string root, string full, out string relative)
    {
        relative = string.Empty;
        try
        {
            string candidate = Path.GetFullPath(full);
            if (!IsInside(root, candidate))
            {
                return false;
            }

            relative = Path.GetRelativePath(root, candidate).Replace('\\', '/');
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool TryRelativeAll(string root, IEnumerable<string>? fulls, out List<string>? relatives)
    {
        relatives = [];
        foreach (string full in fulls ?? Enumerable.Empty<string>())
        {
            if (!TryRelative(root, full, out string relative))
            {
                return false;
            }

            relatives.Add(relative);
        }

        return true;
    }

    private static bool TryRelativeDictionary(string root, IReadOnlyDictionary<string, string>? contents, out Dictionary<string, string>? relatives)
    {
        relatives = [];
        foreach ((string full, string content) in contents ?? new Dictionary<string, string>())
        {
            if (!TryRelative(root, full, out string relative))
            {
                return false;
            }

            relatives[relative] = content;
        }

        return true;
    }

    private static bool AllReadBack(string root, IEnumerable<string>? relatives) =>
        (relatives ?? Enumerable.Empty<string>()).All(relative => TryResolveInside(root, relative, out _));

    private byte[]? ReadBlob(string folder, string sha)
    {
        string path = Path.Combine(folder, BlobsFolder, sha);
        if (!File.Exists(path) || LinkedPaths.HasLinkedPathComponent(_directory, path))
        {
            return null;
        }

        byte[] bytes = File.ReadAllBytes(path);
        return Convert.ToHexString(SHA256.HashData(bytes)) == sha ? bytes : null;
    }

    // Writes beside the target, then moves it over the target, so a reader sees the old file or the new one, never half of one.
    private static void WriteAtomically(string path, byte[] bytes)
    {
        string temporary = path + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }

            throw;
        }
    }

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
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(exception, "A step baseline folder could not be deleted; the next sweep retries it.");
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
