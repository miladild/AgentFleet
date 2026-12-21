using System.Text.RegularExpressions;
using Renci.SshNet;
using static AgentFleet.WorkerPathRules;

namespace AgentFleet;

/// <summary>
/// Copies the hub project to the worker, judges the files already there, records the copy as the baseline, and creates the workspace's git metadata.
/// </summary>
internal sealed class WorkerStaging(WorkerSessionSetup setup, WorkerConnection connection, WorkerRemoteFiles files, WorkerStagedState state,
    ILogger logger, IReadOnlyList<PlanFrozenTestFile> frozenFiles)
{
    /// <summary>Hub files above this size are not staged. A worker file above it stops staging or recovery, so it is preserved.</summary>
    internal const long MaxStagedFileBytes = 20 * 1024 * 1024;

    private string Machine => setup.Machine;

    /// <summary>Fingerprints the staged baseline as the first 16 hex digits of a SHA-256 over its sorted path and hash pairs.</summary>
    public string SnapshotId()
    {
        string contents = string.Join('\n', state.BaselineHashes
            .OrderBy(file => file.Key, StringComparer.Ordinal)
            .Select(file => $"{file.Key}\0{file.Value}"));
        return Sha256Hex.Lower(contents)[..16];
    }

    /// <summary>Returns a copy of the staged baseline whose path lookups ignore case, because one file can be named with different case.</summary>
    public Dictionary<string, string> BaselineHashes() => new(state.BaselineHashes, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Copies the hub project into the worker's staged folder for the plan, after reconciling any files an earlier attempt left
    /// there, and records each copied file's hash as the baseline.
    /// </summary>
    public void Stage(string planId, IReadOnlyList<string> stepFiles, IReadOnlyDictionary<string, string>? lastSynced, CancellationToken cancellationToken)
    {
        ValidatePlanId(planId);
        SetRemoteRoot(planId);
        files.CreateDirectoryTree(state.RemoteRoot);
        state.StagedFiles.Clear();
        state.StepFiles.Clear();
        state.BaselineHashes.Clear();
        foreach (string requested in stepFiles)
        {
            string relative = files.LocalRelativePath(requested);
            if (!string.IsNullOrWhiteSpace(relative)) state.StepFiles.Add(relative.TrimEnd('/'));
        }

        string[] sourceFiles = EnumerateStageSourceFiles();
        ReconcileExistingWorkerFiles(sourceFiles, lastSynced);
        UploadStageFiles(sourceFiles, cancellationToken);
        InitializeWorkspaceGit();
    }

    private static void ValidatePlanId(string planId)
    {
        if (!Regex.IsMatch(planId, "^[a-f0-9]{32}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Worker workspace unavailable: invalid plan id.");
    }

    /// <summary>
    /// Points the session at the staged project of a plan, which lives under the plan's id and this machine's name; no link may sit on that path.
    /// </summary>
    public void SetRemoteRoot(string planId)
    {
        state.RemoteRoot = JoinRemote(setup.Config.Root.TrimEnd('/'), "agentfleet", "plans", planId.ToLowerInvariant(), SafePart(Machine), "project");
        files.EnsureNoLinkComponents(state.RemoteRoot);
    }

    /// <summary>The project-relative form of a hub file path, with forward slashes.</summary>
    public string HubRelativePath(string file) => Path.GetRelativePath(setup.HubRoot, file).Replace('\\', '/');

    /// <summary>Lists the hub files that are staged: allowed ones up to the size limit.</summary>
    public string[] EnumerateStageSourceFiles() =>
        [.. files.EnumerateStageFiles(setup.HubRoot).Where(source => new FileInfo(source).Length <= MaxStagedFileBytes)];

    private void UploadStageFiles(string[] sourceFiles, CancellationToken cancellationToken)
    {
        // Nothing runs on the worker while the files are copied, so each folder is checked for links once, not once per file.
        using IDisposable folders = files.RememberCheckedFolders();
        foreach (string source in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = HubRelativePath(source);
            CopyHubFileToWorker(relative, source);
            state.StagedFiles.Add(relative);
            state.BaselineHashes[relative] = HashFile(source);
        }
    }

    /// <summary>Copies one hub file into the staged project at the same relative path, creating its folders first.</summary>
    public void CopyHubFileToWorker(string relative, string source)
    {
        string destination = JoinRemote(state.RemoteRoot, relative);
        files.EnsureNoLinkComponents(destination);
        files.CreateDirectoryTree(Parent(destination));
        files.UploadHubFile(source, destination);
    }

    private void InitializeWorkspaceGit()
    {
        string gitDirectory = JoinRemote(state.RemoteRoot, ".git");
        if (connection.Sftp!.Exists(gitDirectory)) return;

        const string initialize = "git init -q && git config user.name \"AgentFleet Worker\" && " +
                                  "git config user.email agentfleet@localhost";
        string remoteCommand = WorkerShellCommands.InDirectory(setup.Config.Platform, state.RemoteRoot, initialize);
        using SshCommand command = connection.Ssh!.CreateCommand(remoteCommand);
        command.CommandTimeout = TimeSpan.FromSeconds(60);
        command.Execute();
        if (command.ExitStatus != 0)
        {
            logger.LogInformation("Worker {Machine} has no usable git executable; the isolated workspace remains available without git history.", Machine);
        }
        else
        {
            logger.LogInformation("Created isolated git metadata for the staged project on worker {Machine}; no project files were committed.", Machine);
        }
    }

    // A file already in the worker's project is kept, replaced, removed or refused, judged against the hub and against
    // what was last synced. Refusing stops staging before any hub file is copied over unsynced work.
    private void ReconcileExistingWorkerFiles(string[] sourceFiles, IReadOnlyDictionary<string, string>? lastSynced)
    {
        var sourceByRelative = sourceFiles.ToDictionary(HubRelativePath, StringComparer.OrdinalIgnoreCase);
        foreach (string remote in files.EnumerateRemoteFiles(state.RemoteRoot).ToArray())
        {
            ReconcileExistingWorkerFile(remote, sourceByRelative, lastSynced);
        }
    }

    private void ReconcileExistingWorkerFile(
        string remote,
        IReadOnlyDictionary<string, string> sourceByRelative,
        IReadOnlyDictionary<string, string>? lastSynced)
    {
        SftpClient sftp = connection.Sftp!;
        string relative = RelativeRemote(state.RemoteRoot, remote);
        long size = sftp.GetAttributes(remote).Size;
        if (size > MaxStagedFileBytes)
            throw new InvalidOperationException($"Worker workspace unavailable: existing worker file '{relative}' exceeds 20 MiB; it was preserved.");
        string? syncedHash = null;
        lastSynced?.TryGetValue(relative, out syncedHash);
        bool onHub = sourceByRelative.ContainsKey(relative);
        if (!onHub && syncedHash is null)
            throw new InvalidOperationException($"Worker workspace unavailable: existing worker file '{relative}' is absent from the hub checkout. It may contain unsynced work, so it was preserved.");

        using var content = new MemoryStream();
        sftp.DownloadFile(remote, content);
        string workerHash = HashBytes(content.ToArray());
        bool frozen = IsFrozenFile(relative, frozenFiles, setup.Config.Platform);
        switch (JudgeExistingWorkerFile(workerHash, onHub ? HashFile(sourceByRelative[relative]) : null, syncedHash, frozen))
        {
            case ExistingWorkerFile.Refuse when onHub:
                throw new InvalidOperationException($"Worker workspace unavailable: existing worker file '{relative}' differs from the hub checkout. It may contain unsynced work, so the workspace was preserved.");
            case ExistingWorkerFile.Refuse:
                throw new InvalidOperationException($"Worker workspace unavailable: existing worker file '{relative}' is absent from the hub checkout. It may contain unsynced work, so it was preserved.");
            case ExistingWorkerFile.Remove:
                sftp.DeleteFile(remote);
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
