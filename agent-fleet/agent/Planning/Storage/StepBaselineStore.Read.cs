using System.Text.Json;

namespace AgentFleet;

/// <summary>Reading a stored baseline: the version and fingerprint checks, then each part resolved to a full path inside the project.</summary>
internal sealed partial class StepBaselineStore
{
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

        if (StepBaselinePaths.FullRoot(projectRoot) is not { } root)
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
                return LoadLocked(root, folder, path, stepFingerprint, out whyNot);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException
                                              or NotSupportedException)
        {
            whyNot = "the stored baseline could not be read";
            return null;
        }
    }

    // Runs under the lock: checks the stored file's existence, link, version and fingerprint, then reads its parts.
    private StepBaseline? LoadLocked(string root, string folder, string path, string stepFingerprint, out string? whyNot)
    {
        whyNot = null;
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

        return ResolveStoredBaseline(root, folder, stored, storedFingerprint, out whyNot);
    }

    // Resolves the path lists, the content and the work of a stored baseline. Any refused path makes the whole baseline unreadable.
    private StepBaseline? ResolveStoredBaseline(string root, string folder, StoredBaseline stored, string storedFingerprint, out string? whyNot)
    {
        var filesAtStart = new HashSet<string>(StepBaselinePaths.PathComparer);
        if (!StepBaselinePaths.TryResolveAll(root, stored.FilesAtStart, filesAtStart))
        {
            whyNot = OutsideReason;
            return null;
        }

        if (TryResolveContent(root, stored.ContentAtStart) is not { } contentAtStart)
        {
            whyNot = OutsideReason;
            return null;
        }

        var filesToCreate = new List<string>();
        if (!StepBaselinePaths.TryResolveAll(root, stored.FilesToCreate, filesToCreate))
        {
            whyNot = OutsideReason;
            return null;
        }

        if (!TryResolveWork(root, folder, stored.Work, out PlanTools.WorkSnapshot? work, out whyNot))
        {
            return null;
        }

        return new StepBaseline(storedFingerprint, stored.TakenUtc, filesAtStart, contentAtStart, filesToCreate, work);
    }

    // Each stored path becomes a full path inside the project. Null when one of them is refused.
    private static Dictionary<string, string>? TryResolveContent(string root, Dictionary<string, string>? stored)
    {
        var contentAtStart = new Dictionary<string, string>(StepBaselinePaths.PathComparer);
        foreach ((string relative, string content) in stored ?? new Dictionary<string, string>())
        {
            if (!StepBaselinePaths.TryResolveInside(root, relative, out string full))
            {
                return null;
            }

            contentAtStart[full] = content;
        }

        return contentAtStart;
    }

    // The work snapshot as stored: null when the baseline has none. Returns false with the reason when a part cannot be used.
    private bool TryResolveWork(string root, string folder, StoredWork? storedWork, out PlanTools.WorkSnapshot? work, out string? whyNot)
    {
        work = null;
        whyNot = null;
        if (storedWork is null)
        {
            return true;
        }

        if (storedWork.Head is not { Length: > 0 } head)
        {
            whyNot = "the stored baseline is unreadable";
            return false;
        }

        var files = new Dictionary<string, byte[]>(StepBaselinePaths.PathComparer);
        var untracked = new HashSet<string>(StepBaselinePaths.PathComparer);
        var deleted = new HashSet<string>(StepBaselinePaths.PathComparer);
        var uncaptured = new HashSet<string>(StepBaselinePaths.PathComparer);
        if (!TryReadWorkFiles(root, folder, storedWork.Files, files, uncaptured, out whyNot))
        {
            return false;
        }

        if (!StepBaselinePaths.TryResolveAll(root, storedWork.Untracked, untracked) ||
            !StepBaselinePaths.TryResolveAll(root, storedWork.Deleted, deleted) ||
            !StepBaselinePaths.TryResolveAll(root, storedWork.Uncaptured, uncaptured))
        {
            whyNot = OutsideReason;
            return false;
        }

        work = new PlanTools.WorkSnapshot(head, files, untracked, deleted, uncaptured);
        return true;
    }

    // Reads each changed file's blob. A blob that is missing or no longer matches its name moves the file to the uncaptured set.
    private bool TryReadWorkFiles(
        string root,
        string folder,
        Dictionary<string, string>? storedFiles,
        Dictionary<string, byte[]> files,
        HashSet<string> uncaptured,
        out string? whyNot)
    {
        whyNot = null;
        foreach ((string relative, string sha) in storedFiles ?? new Dictionary<string, string>())
        {
            if (!StepBaselinePaths.TryResolveInside(root, relative, out string full))
            {
                whyNot = OutsideReason;
                return false;
            }

            if (!StepBaselinePaths.IsSha256Hex(sha))
            {
                whyNot = "a stored blob name is not a SHA-256 value";
                return false;
            }

            if (StepBaselineFiles.ReadBlob(_directory, folder, sha) is { } bytes)
            {
                files[full] = bytes;
            }
            else
            {
                uncaptured.Add(full);
            }
        }

        return true;
    }
}
