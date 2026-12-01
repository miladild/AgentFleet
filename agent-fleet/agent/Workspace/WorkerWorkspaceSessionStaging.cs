using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

// Copying the hub project to the worker, recording its baseline, and recovering work left by an interrupted step.
internal sealed partial class WorkerWorkspaceSession
{
    // Hub files above this size are not staged. A worker file above it stops staging or recovery, so it is preserved.
    private const long MaxStagedFileBytes = 20 * 1024 * 1024;

    public string SnapshotId()
    {
        string contents = string.Join('\n', _baselineHashes
            .OrderBy(file => file.Key, StringComparer.Ordinal)
            .Select(file => $"{file.Key}\0{file.Value}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(contents)))[..16].ToLowerInvariant();
    }

    public Dictionary<string, string> BaselineHashes() => new(_baselineHashes, StringComparer.OrdinalIgnoreCase);

    internal void Stage(string planId, PlanStep step, IReadOnlyDictionary<string, string>? lastSynced, CancellationToken cancellationToken)
    {
        ValidatePlanId(planId);
        SetRemoteRoot(planId);
        CreateDirectoryTree(RemoteRoot);
        _stagedFiles.Clear();
        _stepFiles.Clear();
        _baselineHashes.Clear();
        foreach (string requested in step.Files)
        {
            string relative = LocalRelativePath(requested);
            if (!string.IsNullOrWhiteSpace(relative)) _stepFiles.Add(relative.TrimEnd('/'));
        }

        string[] sourceFiles = EnumerateStageSourceFiles();
        ReconcileExistingWorkerFiles(sourceFiles, lastSynced);
        UploadStageFiles(sourceFiles, cancellationToken);
        InitializeWorkspaceGit();
    }

    internal async Task<WorkerWorkspaceRecoveryAnalysis> ReconcileInterruptedAsync(
        PlanRecord plan,
        PlanStep step,
        IReadOnlyDictionary<string, string> baseline,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            UseRecoveryRoot(plan);
            SetRecoveryStepFiles(step);
            RecoverySnapshot snapshot = ReadRecoveryWorkerFiles();
            WorkerWorkspaceRecoveryAnalysis? blocked = ConflictsBlockingRecovery(snapshot);
            if (blocked is not null) return blocked;

            WorkerWorkspaceRecoveryAnalysis analysis = AnalyzeInterruptedFiles(
                plan, step, baseline, snapshot.Hashes, HashHubFilesForRecovery());
            if (!analysis.Safe) return analysis;

            await ApplyRecoveredFilesAsync(analysis.FilesToApply, snapshot.Bytes, cancellationToken);

            // The comparison proved every worker-only change is either already in the hub or named by this step
            // and uncontested. Re-stage the hub snapshot so future tools and checks see one consistent copy.
            Dictionary<string, string> currentHub = CurrentHubStageFiles();
            RestageRemoteFromHub(currentHub, cancellationToken);
            RecordStagedSnapshot(currentHub);
            return analysis;
        }
        finally
        {
            _gate.Release();
        }
    }

    // What the worker holds for the recovered project: the bytes and hashes of every readable file, and the files that
    // could not be read safely (links, or files over the size limit).
    private sealed record RecoverySnapshot(
        Dictionary<string, byte[]> Bytes,
        Dictionary<string, string> Hashes,
        List<string> LinkConflicts,
        List<string> SizeConflicts);

    private static void ValidatePlanId(string planId)
    {
        if (!Regex.IsMatch(planId, "^[a-f0-9]{32}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Worker workspace unavailable: invalid plan id.");
    }

    // The staged project of a plan lives under the plan's id and this machine's name; no link may sit on that path.
    private void SetRemoteRoot(string planId)
    {
        RemoteRoot = JoinRemote(_config.Root.TrimEnd('/'), "agentfleet", "plans", planId.ToLowerInvariant(), SafePart(Machine), "project");
        EnsureNoLinkComponents(RemoteRoot);
    }

    private string HubRelativePath(string file) => Path.GetRelativePath(_hubRoot, file).Replace('\\', '/');

    private string[] EnumerateStageSourceFiles() =>
        EnumerateStageFiles(_hubRoot)
            .Where(source => new FileInfo(source).Length <= MaxStagedFileBytes)
            .ToArray();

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

    private void UploadStageFiles(string[] sourceFiles, CancellationToken cancellationToken)
    {
        foreach (string source in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = HubRelativePath(source);
            CopyHubFileToWorker(relative, source);
            _stagedFiles.Add(relative);
            _baselineHashes[relative] = HashFile(source);
        }
    }

    // Copies one hub file into the staged project at the same relative path, creating its folders first.
    private void CopyHubFileToWorker(string relative, string source)
    {
        string destination = JoinRemote(RemoteRoot, relative);
        EnsureNoLinkComponents(destination);
        CreateDirectoryTree(Parent(destination));
        UploadHubFile(source, destination);
    }

    private void UseRecoveryRoot(PlanRecord plan)
    {
        SetRemoteRoot(plan.Id);
        if (!_sftp!.Exists(RemoteRoot)) throw new IOException($"Worker workspace on {Machine} is missing; its staged baseline could not be checked.");
    }

    private void SetRecoveryStepFiles(PlanStep step)
    {
        _stepFiles.Clear();
        foreach (string requested in step.Files)
        {
            string relative = LocalRelativePath(requested);
            if (!string.IsNullOrWhiteSpace(relative)) _stepFiles.Add(relative);
        }
    }

    private RecoverySnapshot ReadRecoveryWorkerFiles()
    {
        var remoteBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var remoteHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sizeConflicts = new List<string>();
        var linkConflicts = new List<string>();
        foreach (string remote in EnumerateRemoteFilesForRecovery(RemoteRoot, linkConflicts))
        {
            string relative = RelativeRemote(RemoteRoot, remote);
            if (_sftp!.GetAttributes(remote).Size > MaxStagedFileBytes)
            {
                sizeConflicts.Add(relative);
                continue;
            }

            using var content = new MemoryStream();
            _sftp.DownloadFile(remote, content);
            byte[] bytes = content.ToArray();
            remoteBytes.Add(relative, bytes);
            remoteHashes.Add(relative, HashBytes(bytes));
        }

        return new RecoverySnapshot(remoteBytes, remoteHashes, linkConflicts, sizeConflicts);
    }

    // Link conflicts are reported before size conflicts; with neither, recovery goes on and this returns null.
    private static WorkerWorkspaceRecoveryAnalysis? ConflictsBlockingRecovery(RecoverySnapshot snapshot)
    {
        if (snapshot.LinkConflicts.Count > 0)
            return new WorkerWorkspaceRecoveryAnalysis([], [], snapshot.LinkConflicts.Order(StringComparer.OrdinalIgnoreCase).ToArray());
        if (snapshot.SizeConflicts.Count > 0)
            return new WorkerWorkspaceRecoveryAnalysis([], [], snapshot.SizeConflicts.Order(StringComparer.OrdinalIgnoreCase).ToArray());
        return null;
    }

    private Dictionary<string, string> HashHubFilesForRecovery() =>
        EnumerateStageSourceFiles().ToDictionary(HubRelativePath, HashFile, StringComparer.OrdinalIgnoreCase);

    private async Task ApplyRecoveredFilesAsync(
        IReadOnlyList<string> filesToApply,
        Dictionary<string, byte[]> remoteBytes,
        CancellationToken cancellationToken)
    {
        foreach (string relative in filesToApply)
        {
            string local = SafeHubPath(relative);
            if (LinkedPaths.HasLinkedPathComponent(_hubRoot, local))
                throw new UnauthorizedAccessException($"Worker recovery refused a linked hub path: {relative}.");
            if (!remoteBytes.TryGetValue(relative, out byte[]? bytes))
            {
                if (File.Exists(local)) File.Delete(local);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            string temporary = local + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
                File.Move(temporary, local, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }
    }

    private Dictionary<string, string> CurrentHubStageFiles() =>
        EnumerateStageSourceFiles().ToDictionary(HubRelativePath, StringComparer.OrdinalIgnoreCase);

    private void RestageRemoteFromHub(Dictionary<string, string> currentHub, CancellationToken cancellationToken)
    {
        foreach (string remote in EnumerateRemoteFiles(RemoteRoot).ToArray())
        {
            string relative = RelativeRemote(RemoteRoot, remote);
            if (!currentHub.ContainsKey(relative)) _sftp!.DeleteFile(remote);
        }

        foreach ((string relative, string source) in currentHub)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CopyHubFileToWorker(relative, source);
        }
    }

    private void RecordStagedSnapshot(Dictionary<string, string> currentHub)
    {
        _stagedFiles.Clear();
        _baselineHashes.Clear();
        foreach ((string relative, string source) in currentHub)
        {
            _stagedFiles.Add(relative);
            _baselineHashes[relative] = HashFile(source);
        }
    }

    internal static WorkerWorkspaceRecoveryAnalysis AnalyzeInterruptedFiles(
        PlanRecord plan,
        PlanStep step,
        IReadOnlyDictionary<string, string> baseline,
        IReadOnlyDictionary<string, string> remote,
        IReadOnlyDictionary<string, string> hub)
    {
        var changed = new List<string>();
        var apply = new List<string>();
        var conflicts = new List<string>();
        string root = Path.GetFullPath(plan.WorkingDirectory ?? string.Empty);
        string[] paths = baseline.Keys.Concat(remote.Keys).Concat(hub.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string relative in paths)
        {
            if (!IsSafeRelative(relative))
            {
                conflicts.Add(relative);
                continue;
            }

            if (SameFile(remote, baseline, relative)) continue;

            changed.Add(relative);
            string fullPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            bool named = FleetPlanContext.DeclaredPaths(plan, step).Any(declared => FleetPlanContext.Names(declared, fullPath));
            if (!named)
            {
                conflicts.Add(relative);
                continue;
            }

            if (SameFile(hub, remote, relative)) continue;
            if (SameFile(hub, baseline, relative))
            {
                apply.Add(relative);
                continue;
            }

            conflicts.Add(relative);
        }

        return new WorkerWorkspaceRecoveryAnalysis(changed, apply, conflicts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    // Two copies agree when both lack the file, or both hold it with the same hash.
    private static bool SameFile(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right, string relative)
    {
        bool leftExists = left.TryGetValue(relative, out string? leftHash);
        bool rightExists = right.TryGetValue(relative, out string? rightHash);
        return leftExists == rightExists && (!leftExists || string.Equals(leftHash, rightHash, StringComparison.Ordinal));
    }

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
    /// sync (a restart) the safe answer stays the old one: refuse. A frozen test file is the exception: the hub copy is the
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

    private void InitializeWorkspaceGit()
    {
        string gitDirectory = JoinRemote(RemoteRoot, ".git");
        if (_sftp!.Exists(gitDirectory)) return;

        const string initialize = "git init -q && git config user.name \"AgentFleet Worker\" && " +
                                  "git config user.email agentfleet@localhost";
        string remoteCommand = _config.Platform == "windows"
            ? BuildWindowsCommand(RemoteRoot, initialize)
            : $"cd {QuotePosix(RemoteRoot)} && {initialize}";
        using SshCommand command = _ssh!.CreateCommand(remoteCommand);
        command.CommandTimeout = TimeSpan.FromSeconds(60);
        command.Execute();
        if (command.ExitStatus != 0)
        {
            _logger.LogInformation("Worker {Machine} has no usable git executable; the isolated workspace remains available without git history.", Machine);
        }
        else
        {
            _logger.LogInformation("Created isolated git metadata for the staged project on worker {Machine}; no project files were committed.", Machine);
        }
    }
}
