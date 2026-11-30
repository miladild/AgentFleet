using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

// Copying the hub project to the worker, recording its baseline, and recovering work left by an interrupted step.
internal sealed partial class WorkerWorkspaceSession
{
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
        if (!Regex.IsMatch(planId, "^[a-f0-9]{32}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            throw new InvalidOperationException("Worker workspace unavailable: invalid plan id.");

        RemoteRoot = JoinRemote(_config.Root.TrimEnd('/'), "agentfleet", "plans", planId.ToLowerInvariant(), SafePart(Machine), "project");
        EnsureNoLinkComponents(RemoteRoot);
        CreateDirectoryTree(RemoteRoot);
        _stagedFiles.Clear();
        _stepFiles.Clear();
        _baselineHashes.Clear();
        foreach (string requested in step.Files)
        {
            string relative = LocalRelativePath(requested);
            if (!string.IsNullOrWhiteSpace(relative)) _stepFiles.Add(relative.TrimEnd('/'));
        }

        string[] sourceFiles = EnumerateStageFiles(_hubRoot)
            .Where(source => new FileInfo(source).Length <= 20 * 1024 * 1024)
            .ToArray();
        var currentFiles = sourceFiles.Select(source => Path.GetRelativePath(_hubRoot, source).Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sourceByRelative = sourceFiles.ToDictionary(
            source => Path.GetRelativePath(_hubRoot, source).Replace('\\', '/'),
            StringComparer.OrdinalIgnoreCase);
        foreach (string remote in EnumerateRemoteFiles(RemoteRoot).ToArray())
        {
            string relative = RelativeRemote(RemoteRoot, remote);
            long size = _sftp!.GetAttributes(remote).Size;
            if (size > 20 * 1024 * 1024)
                throw new InvalidOperationException($"Worker workspace unavailable: existing worker file '{relative}' exceeds 20 MiB; it was preserved.");
            string? syncedHash = null;
            lastSynced?.TryGetValue(relative, out syncedHash);
            bool onHub = currentFiles.Contains(relative);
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

        foreach (string source in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = Path.GetRelativePath(_hubRoot, source).Replace('\\', '/');
            string destination = JoinRemote(RemoteRoot, relative);
            EnsureNoLinkComponents(destination);
            CreateDirectoryTree(Parent(destination));
            UploadHubFile(source, destination);
            _stagedFiles.Add(relative);
            _baselineHashes[relative] = HashFile(source);
        }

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

    private void UseRecoveryRoot(PlanRecord plan)
    {
        RemoteRoot = JoinRemote(_config.Root.TrimEnd('/'), "agentfleet", "plans", plan.Id.ToLowerInvariant(), SafePart(Machine), "project");
        EnsureNoLinkComponents(RemoteRoot);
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
            if (_sftp!.GetAttributes(remote).Size > 20 * 1024 * 1024)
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

    private Dictionary<string, string> HashHubFilesForRecovery()
    {
        string[] hubFiles = EnumerateStageFiles(_hubRoot)
            .Where(file => new FileInfo(file).Length <= 20 * 1024 * 1024)
            .ToArray();
        return hubFiles.ToDictionary(
            file => Path.GetRelativePath(_hubRoot, file).Replace('\\', '/'),
            HashFile,
            StringComparer.OrdinalIgnoreCase);
    }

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
        EnumerateStageFiles(_hubRoot)
            .Where(file => new FileInfo(file).Length <= 20 * 1024 * 1024)
            .ToDictionary(file => Path.GetRelativePath(_hubRoot, file).Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);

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
            string destination = JoinRemote(RemoteRoot, relative);
            EnsureNoLinkComponents(destination);
            CreateDirectoryTree(Parent(destination));
            UploadHubFile(source, destination);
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

            bool remoteExists = remote.TryGetValue(relative, out string? remoteHash);
            bool baselineExists = baseline.TryGetValue(relative, out string? baselineHash);
            if (remoteExists == baselineExists && (!remoteExists || string.Equals(remoteHash, baselineHash, StringComparison.Ordinal))) continue;

            changed.Add(relative);
            string fullPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            bool named = FleetPlanContext.DeclaredPaths(plan, step).Any(declared => FleetPlanContext.Names(declared, fullPath));
            if (!named)
            {
                conflicts.Add(relative);
                continue;
            }

            bool hubExists = hub.TryGetValue(relative, out string? hubHash);
            if (hubExists == remoteExists && (!hubExists || string.Equals(hubHash, remoteHash, StringComparison.Ordinal))) continue;
            if (hubExists == baselineExists && (!hubExists || string.Equals(hubHash, baselineHash, StringComparison.Ordinal)))
            {
                apply.Add(relative);
                continue;
            }

            conflicts.Add(relative);
        }

        return new WorkerWorkspaceRecoveryAnalysis(changed, apply, conflicts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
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
