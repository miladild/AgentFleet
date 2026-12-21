using static AgentFleet.WorkerPathRules;

namespace AgentFleet;

/// <summary>
/// Brings the worker's changes back to the hub and refreshes the worker from the hub. The caller holds the session's gate.
/// </summary>
internal sealed class WorkerHubSync(WorkerSessionSetup setup, WorkerConnection connection, WorkerRemoteFiles files, WorkerStagedState state,
    ILogger logger, WorkerPlanScope? scope, Action<IReadOnlyDictionary<string, string>>? onSynced)
{
    private readonly IReadOnlyList<PlanFrozenTestFile> _frozenFiles = scope?.FrozenFiles ?? [];
    private readonly DateTimeOffset? _planStartedUtc = scope?.PlanStartedUtc;

    private string Machine => setup.Machine;

    private string Platform => setup.Config.Platform;

    /// <summary>
    /// The remote files a sync compares with the hub. A frozen test file is never one of them, under any spelling the platform
    /// reads as the same name, so the hub copy stays the accepted one.
    /// </summary>
    internal static IReadOnlyList<string> FilesToCompareOnSync(IEnumerable<string> relatives, IReadOnlyList<PlanFrozenTestFile> frozen, string platform) =>
        [.. relatives.Where(relative => AllowedRelative(relative) && !IsFrozenFile(relative, frozen, platform))];

    /// <summary>The staged files a sync may propagate as deleted: gone from the worker, named by the step, and not a frozen test file.</summary>
    /// <remarks>
    /// A file under a link, or under a folder that resolves elsewhere on the worker (<paramref name="blockedFolders"/>), is never a deletion: the
    /// worker did not show it, so it is kept on the hub.
    /// </remarks>
    internal static IReadOnlyList<string> DeletionCandidates(IEnumerable<string> staged, IReadOnlySet<string> remaining,
        IReadOnlyList<PlanFrozenTestFile> frozen, string platform, Func<string, bool> namedByStep,
        IEnumerable<string>? blockedFolders = null, StringComparison comparison = StringComparison.Ordinal)
    {
        string[] blocked = [.. blockedFolders ?? []];
        return [.. staged.Where(path => !remaining.Contains(path) && !IsFrozenFile(path, frozen, platform) && namedByStep(path)
            && BlockingFolder(path, blocked, comparison) is null)];
    }

    /// <summary>The blocked folder that a path equals or lies under, or null when none does.</summary>
    internal static string? BlockingFolder(string path, IEnumerable<string> blockedFolders, StringComparison comparison) =>
        blockedFolders.FirstOrDefault(folder => string.Equals(path, folder, comparison) || path.StartsWith(folder + "/", comparison));

    /// <summary>Copies the worker's changes back to the hub; when any file conflicts with a hub-side edit, nothing from the sync is applied.</summary>
    public async Task SyncToHubAsync(CancellationToken cancellationToken)
    {
        if (!connection.Sftp!.Exists(state.RemoteRoot))
            throw new IOException($"Worker workspace on {Machine} disappeared; no files were synced to the hub.");

        var sizes = new Dictionary<string, long>(StringComparer.Ordinal);
        var blockedFolders = new List<string>();
        var remoteFiles = files.EnumerateRemoteFiles(state.RemoteRoot, sizes, blockedFolders).ToArray();
        var remaining = new HashSet<string>(remoteFiles.Select(file => RequireRelative(state.RemoteRoot, file)), StringComparer.OrdinalIgnoreCase);
        var pendingWrites = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var remoteHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pendingDeletes = new List<string>();
        var conflicts = new List<string>();
        CompareWorkerFilesWithHub(sizes, pendingWrites, remoteHashes, conflicts, cancellationToken);
        CollectWorkerDeletions(remaining, pendingDeletes, conflicts, blockedFolders);

        if (conflicts.Count > 0)
        {
            throw new IOException($"Worker sync on {Machine} found hub-side edits made during this attempt in: {string.Join(", ", conflicts.Take(10))}. Nothing from this sync was applied; review the conflicting files before retrying.");
        }

        await ApplySyncToHubAsync(pendingWrites, pendingDeletes, cancellationToken);
        RecordSyncedState(remaining, remoteHashes);
        logger.LogInformation("Synced worker {Machine} workspace back to the plan project ({FileCount} files).", Machine, remaining.Count);
    }

    // Decides, for each worker file, whether it is a hub write or a conflict. Nothing is written here.
    private void CompareWorkerFilesWithHub(Dictionary<string, long> listed, Dictionary<string, byte[]> pendingWrites,
        Dictionary<string, string> remoteHashes, List<string> conflicts, CancellationToken cancellationToken)
    {
        var sizes = listed.ToDictionary(file => RequireRelative(state.RemoteRoot, file.Key), file => file.Value, StringComparer.Ordinal);
        // A frozen test file is never carried to the hub, so the hub copy stays the accepted one (no write, no conflict).
        foreach (string relative in FilesToCompareOnSync(sizes.Keys, _frozenFiles, Platform))
        {
            cancellationToken.ThrowIfCancellationRequested();
            RefuseOversizedWorkerFile(relative, sizes[relative]);
            string local = files.SafeHubPath(relative);
            byte[] bytes = DownloadWorkerFile(relative);
            // The file may have grown since the folder was listed.
            RefuseOversizedWorkerFile(relative, bytes.LongLength);
            string remoteHash = HashBytes(bytes);
            remoteHashes[relative] = remoteHash;

            state.BaselineHashes.TryGetValue(relative, out string? baseline);
            if (baseline == remoteHash)
            {
                // This worker copy did not change the file. Keep any new hub-side edit/deletion;
                // RefreshFromHubAsync below will bring it back to the worker.
                continue;
            }

            string? localHash = File.Exists(local) ? HashFile(local) : null;
            if (IsWorkerEditConflict(baseline, localHash, remoteHash))
            {
                conflicts.Add(relative);
            }
            else if (localHash != remoteHash)
            {
                pendingWrites[relative] = bytes;
            }
        }
    }

    /// <summary>Refuses a worker output over the size limit, by the size the folder listing reported for it.</summary>
    internal static void RefuseOversizedWorkerFile(string relative, long size)
    {
        if (size > 20 * 1024 * 1024)
            throw new IOException($"Worker sync refused an output larger than 20 MiB: {relative}.");
    }

    private byte[] DownloadWorkerFile(string relative)
    {
        using var content = new MemoryStream();
        connection.Sftp!.DownloadFile(JoinRemote(state.RemoteRoot, relative), content);
        return content.ToArray();
    }

    // The worker copy differs from the hub copy (checked by the caller). It is a conflict when the hub copy was removed since the
    // last sync, or when the hub copy was edited since then and the local copy is not already the worker's copy.
    private static bool IsWorkerEditConflict(string? baseline, string? localHash, string remoteHash) =>
        (baseline is not null && localHash is null) ||
        (localHash is not null && localHash != baseline && localHash != remoteHash);

    // Propagate intentional workspace deletions, but only for files this manager staged and only inside
    // the original project. If SFTP could not enumerate the workspace, the guard above prevents deletion.
    private void CollectWorkerDeletions(HashSet<string> remaining, List<string> pendingDeletes, List<string> conflicts, List<string> blockedFolders)
    {
        StringComparison comparison = string.Equals(Platform, "windows", StringComparison.OrdinalIgnoreCase)
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string staged in state.StagedFiles)
        {
            if (remaining.Contains(staged) || BlockingFolder(staged, blockedFolders, comparison) is not { } link) continue;
            logger.LogWarning("Kept hub file {Path} on sync: the worker path under {Link} is a link or resolves elsewhere, so the worker's copy of it was not read.",
                staged, link);
        }

        foreach (string relative in DeletionCandidates(state.StagedFiles, remaining, _frozenFiles, Platform, MayDeleteOnHub, blockedFolders, comparison))
        {
            string local = files.SafeHubPath(relative);
            string? baseline = state.BaselineHashes.GetValueOrDefault(relative);
            string? localHash = File.Exists(local) ? HashFile(local) : null;
            if (localHash is not null && localHash != baseline)
            {
                conflicts.Add(relative);
            }
            else if (localHash is not null)
            {
                pendingDeletes.Add(local);
            }
        }
    }

    private async Task ApplySyncToHubAsync(Dictionary<string, byte[]> pendingWrites, List<string> pendingDeletes, CancellationToken cancellationToken)
    {
        foreach ((string relative, byte[] bytes) in pendingWrites)
        {
            string local = files.SafeHubPath(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            await File.WriteAllBytesAsync(local, bytes, cancellationToken);
        }
        foreach (string local in pendingDeletes) File.Delete(local);
    }

    private void RecordSyncedState(HashSet<string> remaining, Dictionary<string, string> remoteHashes)
    {
        state.StagedFiles.Clear();
        foreach (string relative in remaining.Where(AllowedRelative)) state.StagedFiles.Add(relative);
        state.BaselineHashes.Clear();
        foreach ((string relative, string hash) in remoteHashes) state.BaselineHashes[relative] = hash;
        state.BaselineIsWorkerCopy = true;
        onSynced?.Invoke(new Dictionary<string, string>(remoteHashes, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Gives the worker the hub's files up to the size limit and records them as the new baseline; larger files are skipped. With
    /// <paramref name="changedOnly"/>, asked for by a caller that synced just before and ran nothing on the worker since, the worker
    /// already holds every file whose hash that sync recorded, so only the hub files that differ (an earlier step's work put back, a
    /// hub-side edit, a frozen test file) are uploaded. Before, every project file was uploaded after every attempt, each with all
    /// its folders checked over SFTP. Any other refresh, or one whose sync did not finish, uploads every file.
    /// </summary>
    /// <returns>How many files were uploaded.</returns>
    public int RefreshFromHub(bool changedOnly, CancellationToken cancellationToken)
    {
        // Read and cleared first, so a refresh that fails part way and is tried again after a reconnect uploads everything.
        bool baselineIsWorkerCopy = changedOnly && state.BaselineIsWorkerCopy;
        state.BaselineIsWorkerCopy = false;
        int uploaded = 0;
        using IDisposable folders = files.RememberCheckedFolders();
        foreach (string source in files.EnumerateStageFiles(setup.HubRoot))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileInfo info = new(source);
            if (info.Length > 20 * 1024 * 1024) continue;
            string relative = Path.GetRelativePath(setup.HubRoot, source).Replace('\\', '/');
            string hash = HashFile(source);
            if (NeedsUpload(baselineIsWorkerCopy, state.BaselineHashes, relative, hash))
            {
                string destination = JoinRemote(state.RemoteRoot, relative);
                files.EnsureNoLinkComponents(destination);
                files.CreateDirectoryTree(Parent(destination));
                files.UploadHubFile(source, destination);
                uploaded++;
            }

            state.StagedFiles.Add(relative);
            state.BaselineHashes[relative] = hash;
        }

        logger.LogInformation("Refreshed worker {Machine} from the hub ({Uploaded} files uploaded).", Machine, uploaded);
        return uploaded;
    }

    /// <summary>
    /// Whether a refresh uploads a hub file: always, unless the baseline is known to be the worker's copy (right after a sync) and
    /// it holds this exact hash for the file.
    /// </summary>
    internal static bool NeedsUpload(bool baselineIsWorkerCopy, IReadOnlyDictionary<string, string> baseline, string relative, string hubHash) =>
        !baselineIsWorkerCopy || !baseline.TryGetValue(relative, out string? onWorker) || onWorker != hubHash;

    // A file the worker deleted may go from the hub when the step names it, or when it was created on the hub after the plan
    // started: it is a leftover of this run (a scratch script the worker wrote and removed), not something the project had before.
    private bool MayDeleteOnHub(string relative) =>
        IsNamedByStep(relative) || CreatedSincePlanStarted(files.SafeHubPath(relative), _planStartedUtc);

    /// <summary>Reports whether a hub file was created at or after the plan started, which tells a file the run made from one the project already had.</summary>
    internal static bool CreatedSincePlanStarted(string localPath, DateTimeOffset? planStartedUtc) =>
        planStartedUtc is { } started && File.Exists(localPath) && new DateTimeOffset(File.GetCreationTimeUtc(localPath), TimeSpan.Zero) >= started;

    private bool IsNamedByStep(string relative)
    {
        string fullPath = Path.GetFullPath(Path.Combine(setup.HubRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        return state.StepFiles.Any(declared => DeclaredPathMatch.Names(
            Path.GetFullPath(Path.Combine(setup.HubRoot, declared.Replace('/', Path.DirectorySeparatorChar))), fullPath));
    }
}
