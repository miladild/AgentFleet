namespace AgentFleet;

/// <summary>
/// Deciding what happens to files already on the worker when the project is staged again, judged against the hub and the last sync.
/// </summary>
internal sealed partial class WorkerWorkspaceSession
{
    // A file already in the worker's project is kept, replaced, removed or refused, judged against the hub and against
    // what was last synced. Refusing stops staging before any hub file is copied over unsynced work.
    private void ReconcileExistingWorkerFiles(string[] sourceFiles, IReadOnlyDictionary<string, string>? lastSynced)
    {
        var sourceByRelative = sourceFiles.ToDictionary(HubRelativePath, StringComparer.OrdinalIgnoreCase);
        foreach (string remote in EnumerateRemoteFiles(RemoteRoot).ToArray())
        {
            ReconcileExistingWorkerFile(remote, sourceByRelative, lastSynced);
        }
    }

    private void ReconcileExistingWorkerFile(
        string remote,
        IReadOnlyDictionary<string, string> sourceByRelative,
        IReadOnlyDictionary<string, string>? lastSynced)
    {
        string relative = RelativeRemote(RemoteRoot, remote);
        long size = _sftp!.GetAttributes(remote).Size;
        if (size > MaxStagedFileBytes)
            throw new InvalidOperationException($"Worker workspace unavailable: existing worker file '{relative}' exceeds 20 MiB; it was preserved.");
        string? syncedHash = null;
        lastSynced?.TryGetValue(relative, out syncedHash);
        bool onHub = sourceByRelative.ContainsKey(relative);
        if (!onHub && syncedHash is null)
            throw new InvalidOperationException($"Worker workspace unavailable: existing worker file '{relative}' is absent from the hub checkout. It may contain unsynced work, so it was preserved.");

        using var content = new MemoryStream();
        _sftp.DownloadFile(remote, content);
        string workerHash = HashBytes(content.ToArray());
        switch (JudgeExistingWorkerFile(workerHash, onHub ? HashFile(sourceByRelative[relative]) : null, syncedHash, IsFrozen(relative)))
        {
            case ExistingWorkerFile.Refuse when onHub:
                throw new InvalidOperationException($"Worker workspace unavailable: existing worker file '{relative}' differs from the hub checkout. It may contain unsynced work, so the workspace was preserved.");
            case ExistingWorkerFile.Refuse:
                throw new InvalidOperationException($"Worker workspace unavailable: existing worker file '{relative}' is absent from the hub checkout. It may contain unsynced work, so it was preserved.");
            case ExistingWorkerFile.Remove:
                _sftp.DeleteFile(remote);
                break;
        }
    }

    /// <summary>
    /// What staging does with a file already on the worker: keep it, replace it with the hub's copy, remove it, or refuse and stop.
    /// </summary>
    internal enum ExistingWorkerFile
    {
        /// <summary>The worker's copy is the hub's: nothing to do.</summary>
        Matches,
        /// <summary>The hub has moved on and the worker's copy is as it was synced: it is replaced by the hub's.</summary>
        Replace,
        /// <summary>The hub no longer has the file and the worker's copy is as it was synced: it is removed.</summary>
        Remove,
        /// <summary>The worker's copy was changed after the last sync (or is unknown): it may be unsynced work, so staging stops.</summary>
        Refuse
    }

    /// <summary>
    /// What to do with a file already in a worker's workspace when the project is staged again. A file that differs from the
    /// hub's is unsynced work only if it also differs from what the worker held at the last sync; when it is exactly that,
    /// nobody touched it there and the hub (which the runner or the user changed since) is the truth. Without a recorded
    /// sync (after a restart) the safe answer is to refuse. A frozen test file is the exception: the hub copy is the
    /// accepted one and the worker's copy is never synced back, so a frozen file that differs from the hub's is replaced by it.
    /// </summary>
    internal static ExistingWorkerFile JudgeExistingWorkerFile(string workerHash, string? hubHash, string? lastSyncedHash, bool frozen = false)
    {
        if (hubHash is not null && string.Equals(workerHash, hubHash, StringComparison.Ordinal))
        {
            return ExistingWorkerFile.Matches;
        }

        if (frozen && hubHash is not null)
        {
            return ExistingWorkerFile.Replace;
        }

        if (lastSyncedHash is null || !string.Equals(workerHash, lastSyncedHash, StringComparison.Ordinal))
        {
            return ExistingWorkerFile.Refuse;
        }

        return hubHash is null ? ExistingWorkerFile.Remove : ExistingWorkerFile.Replace;
    }
}
