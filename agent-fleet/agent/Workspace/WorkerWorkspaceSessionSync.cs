using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>Brings the worker's changes back to the hub, refreshes the worker from the hub, and uploads hub files.</summary>
internal sealed partial class WorkerWorkspaceSession
{
    /// <summary>
    /// The remote files a sync compares with the hub. A frozen test file is never one of them, under any spelling the platform
    /// reads as the same name, so the hub copy stays the accepted one.
    /// </summary>
    internal static IReadOnlyList<string> FilesToCompareOnSync(IEnumerable<string> relatives, IReadOnlyList<PlanFrozenTestFile> frozen, string platform) =>
        relatives.Where(relative => AllowedRelative(relative) && !IsFrozenFile(relative, frozen, platform)).ToArray();

    /// <summary>The staged files a sync may propagate as deleted: gone from the worker, named by the step, and not a frozen test file.</summary>
    internal static IReadOnlyList<string> DeletionCandidates(IEnumerable<string> staged, IReadOnlySet<string> remaining,
        IReadOnlyList<PlanFrozenTestFile> frozen, string platform, Func<string, bool> namedByStep) =>
        staged.Where(path => !remaining.Contains(path) && !IsFrozenFile(path, frozen, platform) && namedByStep(path)).ToArray();

    /// <summary>Copies the worker's changes back to the hub; when any file conflicts with a hub-side edit, nothing from the sync is applied.</summary>
    public async Task SyncToHubAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_sftp!.Exists(RemoteRoot))
                throw new IOException($"Worker workspace on {Machine} disappeared; no files were synced to the hub.");

            var remoteFiles = EnumerateRemoteFiles(RemoteRoot).ToArray();
            var remaining = new HashSet<string>(remoteFiles.Select(file => RelativeRemote(RemoteRoot, file)), StringComparer.OrdinalIgnoreCase);
            var pendingWrites = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var remoteHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var pendingDeletes = new List<string>();
            var conflicts = new List<string>();
            CompareWorkerFilesWithHub(remoteFiles, pendingWrites, remoteHashes, conflicts, cancellationToken);
            CollectWorkerDeletions(remaining, pendingDeletes, conflicts);

            if (conflicts.Count > 0)
            {
                throw new IOException($"Worker sync on {Machine} found hub-side edits made during this attempt in: {string.Join(", ", conflicts.Take(10))}. Nothing from this sync was applied; review the conflicting files before retrying.");
            }

            await ApplySyncToHubAsync(pendingWrites, pendingDeletes, cancellationToken);
            RecordSyncedState(remaining, remoteHashes);
            _logger.LogInformation("Synced worker {Machine} workspace back to the plan project ({FileCount} files).", Machine, remaining.Count);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Decides, for each worker file, whether it is a hub write or a conflict. Nothing is written here.
    private void CompareWorkerFilesWithHub(string[] remoteFiles, Dictionary<string, byte[]> pendingWrites,
        Dictionary<string, string> remoteHashes, List<string> conflicts, CancellationToken cancellationToken)
    {
        // A frozen test file is never carried to the hub, so the hub copy stays the accepted one (no write, no conflict).
        foreach (string relative in FilesToCompareOnSync(remoteFiles.Select(file => RelativeRemote(RemoteRoot, file)), _frozenFiles, _config.Platform))
        {
            cancellationToken.ThrowIfCancellationRequested();
            RefuseOversizedWorkerFile(relative);
            string local = SafeHubPath(relative);
            byte[] bytes = DownloadWorkerFile(relative);
            string remoteHash = HashBytes(bytes);
            remoteHashes[relative] = remoteHash;

            _baselineHashes.TryGetValue(relative, out string? baseline);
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

    private void RefuseOversizedWorkerFile(string relative)
    {
        if (_sftp!.GetAttributes(JoinRemote(RemoteRoot, relative)).Size > 20 * 1024 * 1024)
            throw new IOException($"Worker sync refused an output larger than 20 MiB: {relative}.");
    }

    private byte[] DownloadWorkerFile(string relative)
    {
        using var content = new MemoryStream();
        _sftp!.DownloadFile(JoinRemote(RemoteRoot, relative), content);
        return content.ToArray();
    }

    // The worker copy differs from the hub copy (checked by the caller). It is a conflict when the hub copy was removed since the
    // last sync, or when the hub copy was edited since then and the local copy is not already the worker's copy.
    private static bool IsWorkerEditConflict(string? baseline, string? localHash, string remoteHash) =>
        (baseline is not null && localHash is null) ||
        (localHash is not null && localHash != baseline && localHash != remoteHash);

    // Propagate intentional workspace deletions, but only for files this manager staged and only inside
    // the original project. If SFTP could not enumerate the workspace, the guard above prevents deletion.
    private void CollectWorkerDeletions(HashSet<string> remaining, List<string> pendingDeletes, List<string> conflicts)
    {
        foreach (string relative in DeletionCandidates(_stagedFiles, remaining, _frozenFiles, _config.Platform, MayDeleteOnHub))
        {
            string local = SafeHubPath(relative);
            string? baseline = _baselineHashes.GetValueOrDefault(relative);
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
            string local = SafeHubPath(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            await File.WriteAllBytesAsync(local, bytes, cancellationToken);
        }
        foreach (string local in pendingDeletes) File.Delete(local);
    }

    private void RecordSyncedState(HashSet<string> remaining, Dictionary<string, string> remoteHashes)
    {
        _stagedFiles.Clear();
        foreach (string relative in remaining.Where(AllowedRelative)) _stagedFiles.Add(relative);
        _baselineHashes.Clear();
        foreach ((string relative, string hash) in remoteHashes) _baselineHashes[relative] = hash;
        _onSynced?.Invoke(new Dictionary<string, string>(remoteHashes, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Uploads every hub file up to the size limit to the worker and records it as the new baseline; larger files are skipped.</summary>
    public async Task RefreshFromHubAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            foreach (string source in EnumerateStageFiles(_hubRoot))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileInfo info = new(source);
                if (info.Length > 20 * 1024 * 1024) continue;
                string relative = Path.GetRelativePath(_hubRoot, source).Replace('\\', '/');
                string destination = JoinRemote(RemoteRoot, relative);
                EnsureNoLinkComponents(destination);
                CreateDirectoryTree(Parent(destination));
                UploadHubFile(source, destination);
                _stagedFiles.Add(relative);
                _baselineHashes[relative] = HashFile(source);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // A file the worker deleted may go from the hub when the step names it, or when it was created on the hub after the plan
    // started: it is a leftover of this run (a scratch script the worker wrote and removed), not something the project had before.
    private bool MayDeleteOnHub(string relative) =>
        IsNamedByStep(relative) || CreatedSincePlanStarted(SafeHubPath(relative), _planStartedUtc);

    /// <summary>Reports whether a hub file was created at or after the plan started, which tells a file the run made from one the project already had.</summary>
    internal static bool CreatedSincePlanStarted(string localPath, DateTimeOffset? planStartedUtc) =>
        planStartedUtc is { } started && File.Exists(localPath) && new DateTimeOffset(File.GetCreationTimeUtc(localPath), TimeSpan.Zero) >= started;

    private bool IsNamedByStep(string relative)
    {
        string fullPath = Path.GetFullPath(Path.Combine(_hubRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        return _stepFiles.Any(declared => FleetPlanContext.Names(
            Path.GetFullPath(Path.Combine(_hubRoot, declared.Replace('/', Path.DirectorySeparatorChar))), fullPath));
    }

    // Uploads one hub file. On a Linux worker a script that is meant to be run keeps the right to run (see UploadKeepingMode).
    private void UploadHubFile(string source, string destination) =>
        UploadKeepingMode(new HubFileUpload(source, destination), string.Equals(_config.Platform, "linux", StringComparison.OrdinalIgnoreCase),
            (stream, path) => _sftp!.UploadFile(stream, path, canOverride: true),
            (path, mode) => _sftp!.ChangePermissions(path, mode));

    /// <summary>
    /// Uploads a file and, for a Linux worker, makes it executable when it was meant to be: an upload gives a new file the default
    /// mode, so a project's own script (`./gradlew`, `scripts/check.sh`) would fail with "Permission denied" on the worker. On a
    /// Windows hub there is no mode to copy, so a file that starts with `#!` is taken to be a script; on a Unix hub the file's own
    /// execute bit decides. Other files are left as the upload made them, and nothing is changed for a Windows worker.
    /// </summary>
    internal static void UploadKeepingMode(HubFileUpload file, bool linuxWorker, Action<Stream, string> upload, Action<string, short> setMode,
        HubFileOpenRetry? openRetry = null)
    {
        HubFileOpenRetry retry = openRetry ?? new(HubFileOpenPauses, Thread.Sleep);
        using FileStream input = OpenHubFile(file.Source, retry.Pauses, retry.Sleep);
        bool executable = linuxWorker && IsMeantToBeExecuted(input, file.Source);
        input.Position = 0;
        upload(input, file.Destination);
        if (executable)
        {
            setMode(file.Destination, 755);
        }
    }

    /// <summary>
    /// Opens a hub file for reading. A file error (not found, in use) is tried again after each pause; any other error, and the
    /// error from the last attempt, is thrown.
    /// </summary>
    internal static FileStream OpenHubFile(string source, IReadOnlyList<TimeSpan> pauses, Action<TimeSpan> sleep)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return File.OpenRead(source);
            }
            catch (IOException) when (attempt < pauses.Count)
            {
                sleep(pauses[attempt]);
            }
        }
    }

    /// <summary>Reports whether a hub file is meant to be run: on a Unix hub its execute bit decides, on a Windows hub a leading #! line does.</summary>
    internal static bool IsMeantToBeExecuted(FileStream input, string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;
        }

        return input.ReadByte() == '#' && input.ReadByte() == '!';
    }
}
