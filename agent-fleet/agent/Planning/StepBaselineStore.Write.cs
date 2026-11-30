using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

/// <summary>Saving a step baseline: the paths are converted and checked first, then the blobs and the baseline file are written.</summary>
internal sealed partial class StepBaselineStore
{
    /// <summary>
    /// Stores a step's baseline. Returns false, and stores nothing, when a baseline is already on disk (the first one stays; a retake
    /// deletes the step's folder first), when a path is outside the project folder, or when the write fails.
    /// </summary>
    internal bool Save(string planId, int stepId, string projectRoot, StepBaseline baseline)
    {
        if (!ValidIds(planId, stepId) || StepBaselinePaths.FullRoot(projectRoot) is not { } root)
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

                var blobs = new List<(string Sha, byte[] Bytes)>();
                if (TryPrepareBaseline(root, baseline, blobs) is not { } stored)
                {
                    return false;
                }

                if (LinkedPaths.HasLinkedPathComponent(_directory, path) || Directory.Exists(path))
                {
                    return false;
                }

                WriteBaseline(folder, path, stored, blobs);
                return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _logger.LogWarning(exception, "A step baseline could not be saved for plan {PlanId} step {StepId}.", planId, stepId);
            return false;
        }
    }

    // Every path is converted before anything is written, so a refused baseline leaves no blob behind.
    // Returns the stored form, or null when a path is outside the project folder or passes through a link.
    private StoredBaseline? TryPrepareBaseline(string root, StepBaseline baseline, List<(string Sha, byte[] Bytes)> blobs)
    {
        if (!StepBaselinePaths.TryRelativeAll(root, baseline.FilesAtStart, out List<string>? filesAtStart) ||
            !StepBaselinePaths.TryRelativeAll(root, baseline.FilesToCreate, out List<string>? filesToCreate) ||
            !StepBaselinePaths.TryRelativeDictionary(root, baseline.ContentAtStart, out Dictionary<string, string>? contentAtStart))
        {
            _logger.LogWarning("A step baseline was not saved because a path is outside the project folder.");
            return null;
        }

        StoredWork? storedWork = null;
        if (baseline.Work is { } work && !TryPrepareWork(root, work, blobs, out storedWork))
        {
            return null;
        }

        // Each stored path must read back: a path that a load would refuse (for example one through a link) is not saved.
        if (!StepBaselinePaths.AllReadBack(root, filesAtStart) || !StepBaselinePaths.AllReadBack(root, filesToCreate) ||
            !StepBaselinePaths.AllReadBack(root, contentAtStart?.Keys) ||
            (storedWork is not null && (!StepBaselinePaths.AllReadBack(root, storedWork.Files?.Keys) ||
                !StepBaselinePaths.AllReadBack(root, storedWork.Untracked) || !StepBaselinePaths.AllReadBack(root, storedWork.Deleted) ||
                !StepBaselinePaths.AllReadBack(root, storedWork.Uncaptured))))
        {
            _logger.LogWarning("A step baseline was not saved because a path passes through a link.");
            return null;
        }

        return new StoredBaseline(
            CurrentVersion,
            baseline.TakenUtc,
            baseline.StepFingerprint,
            filesAtStart,
            contentAtStart,
            filesToCreate,
            storedWork);
    }

    // Hashes each changed file into a blob and converts the work paths. Returns false when a path is outside the project folder.
    private bool TryPrepareWork(string root, PlanTools.WorkSnapshot work, List<(string Sha, byte[] Bytes)> blobs, out StoredWork? storedWork)
    {
        storedWork = null;
        var files = new Dictionary<string, string>();
        foreach ((string full, byte[] bytes) in work.Files)
        {
            if (!StepBaselinePaths.TryRelative(root, full, out string relative))
            {
                _logger.LogWarning("A step baseline was not saved because a changed file is outside the project folder.");
                return false;
            }

            string sha = Convert.ToHexString(SHA256.HashData(bytes));
            files[relative] = sha;
            blobs.Add((sha, bytes));
        }

        if (!StepBaselinePaths.TryRelativeAll(root, work.Untracked, out List<string>? untracked) ||
            !StepBaselinePaths.TryRelativeAll(root, work.Deleted, out List<string>? deleted) ||
            !StepBaselinePaths.TryRelativeAll(root, work.Uncaptured, out List<string>? uncaptured))
        {
            _logger.LogWarning("A step baseline was not saved because a work path is outside the project folder.");
            return false;
        }

        storedWork = new StoredWork(work.Head, files, untracked, deleted, uncaptured);
        return true;
    }

    // Runs under the lock: the blobs first, then the baseline file that refers to them.
    private void WriteBaseline(string folder, string path, StoredBaseline stored, List<(string Sha, byte[] Bytes)> blobs)
    {
        Directory.CreateDirectory(folder);
        foreach ((string sha, byte[] bytes) in blobs)
        {
            StepBaselineFiles.WriteAtomically(Path.Combine(folder, StepBaselineFiles.BlobsFolder, sha), bytes);
        }

        StepBaselineFiles.WriteAtomically(path, JsonSerializer.SerializeToUtf8Bytes(stored, Options));
    }
}
