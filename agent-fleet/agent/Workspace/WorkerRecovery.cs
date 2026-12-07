using static AgentFleet.WorkerPathRules;

namespace AgentFleet;

/// <summary>
/// Reads what an interrupted step left on the worker, decides file by file which changes are safe to bring back to the hub,
/// applies them, and restages the worker from the hub. The caller holds the session's gate.
/// </summary>
internal sealed class WorkerRecovery(WorkerSessionSetup setup, WorkerConnection connection, WorkerRemoteFiles files, WorkerStaging staging, WorkerStagedState state)
{
    /// <summary>
    /// Compares the worker's copy of the project with the staged baseline and the hub, applies the changes that are safe, and
    /// re-stages the hub copy so later tools see one consistent project. Nothing is applied when a conflict blocks recovery.
    /// </summary>
    public async Task<WorkerWorkspaceRecoveryAnalysis> ReconcileInterruptedAsync(
        WorkerStepScope scope,
        IReadOnlyDictionary<string, string> baseline,
        CancellationToken cancellationToken)
    {
        UseRecoveryRoot(scope.PlanId);
        SetRecoveryStepFiles(scope.StepFiles);
        RecoverySnapshot snapshot = ReadRecoveryWorkerFiles();
        WorkerWorkspaceRecoveryAnalysis? blocked = ConflictsBlockingRecovery(snapshot);
        if (blocked is not null) return blocked;

        WorkerWorkspaceRecoveryAnalysis analysis = AnalyzeInterruptedFiles(
            scope, baseline, snapshot.Hashes, HashHubFilesForRecovery());
        if (!analysis.Safe) return analysis;

        await ApplyRecoveredFilesAsync(analysis.FilesToApply, snapshot.Bytes, cancellationToken);

        // The comparison proved every worker-only change is either already in the hub or named by this step
        // and uncontested. Re-stage the hub snapshot so future tools and checks see one consistent copy.
        Dictionary<string, string> currentHub = CurrentHubStageFiles();
        RestageRemoteFromHub(currentHub, cancellationToken);
        RecordStagedSnapshot(currentHub);
        return analysis;
    }

    /// <summary>
    /// Sorts each file the interrupted step touched into changed, safe to apply, or conflicting, by comparing the staged baseline,
    /// the worker's copy and the hub's copy. A file the step does not name is never marked safe on its own.
    /// </summary>
    internal static WorkerWorkspaceRecoveryAnalysis AnalyzeInterruptedFiles(
        WorkerStepScope scope,
        IReadOnlyDictionary<string, string> baseline,
        IReadOnlyDictionary<string, string> remote,
        IReadOnlyDictionary<string, string> hub)
    {
        var changed = new List<string>();
        var apply = new List<string>();
        var conflicts = new List<string>();
        string root = Path.GetFullPath(scope.WorkingDirectory ?? string.Empty);
        string[] paths = [.. baseline.Keys.Concat(remote.Keys).Concat(hub.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
        foreach (string relative in paths)
        {
            if (!IsSafeRelative(relative))
            {
                conflicts.Add(relative);
                continue;
            }

            if (SameFile(remote, baseline, relative)) continue;

            changed.Add(relative);
            if (!IsDeclaredByStep(scope, root, relative))
            {
                conflicts.Add(relative);
                continue;
            }

            if (SameFile(hub, remote, relative)) continue;
            if (SameFile(hub, baseline, relative)) apply.Add(relative);
            else conflicts.Add(relative);
        }

        return new WorkerWorkspaceRecoveryAnalysis(changed, apply, [.. conflicts.Distinct(StringComparer.OrdinalIgnoreCase)]);
    }

    // A changed file the step does not name is never applied on its own: the worker's copy would be a change nobody asked for.
    private static bool IsDeclaredByStep(WorkerStepScope scope, string root, string relative)
    {
        string fullPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        return scope.DeclaredPaths().Any(declared => DeclaredPathMatch.Names(declared, fullPath));
    }

    // Two copies agree when both lack the file, or both hold it with the same hash.
    private static bool SameFile(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right, string relative)
    {
        bool leftExists = left.TryGetValue(relative, out string? leftHash);
        bool rightExists = right.TryGetValue(relative, out string? rightHash);
        return leftExists == rightExists && (!leftExists || string.Equals(leftHash, rightHash, StringComparison.Ordinal));
    }

    // What the worker holds for the recovered project: the bytes and hashes of every readable file, and the files that
    // could not be read safely (links, or files over the size limit).
    private sealed record RecoverySnapshot(
        Dictionary<string, byte[]> Bytes,
        Dictionary<string, string> Hashes,
        List<string> LinkConflicts,
        List<string> SizeConflicts);

    private void UseRecoveryRoot(string planId)
    {
        staging.SetRemoteRoot(planId);
        if (!connection.Sftp!.Exists(state.RemoteRoot)) throw new IOException($"Worker workspace on {setup.Machine} is missing; its staged baseline could not be checked.");
    }

    private void SetRecoveryStepFiles(IReadOnlyList<string> stepFiles)
    {
        state.StepFiles.Clear();
        foreach (string requested in stepFiles)
        {
            string relative = files.LocalRelativePath(requested);
            if (!string.IsNullOrWhiteSpace(relative)) state.StepFiles.Add(relative);
        }
    }

    private RecoverySnapshot ReadRecoveryWorkerFiles()
    {
        var sftp = connection.Sftp!;
        var remoteBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var remoteHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sizeConflicts = new List<string>();
        var linkConflicts = new List<string>();
        foreach (string remote in files.EnumerateRemoteFilesForRecovery(state.RemoteRoot, linkConflicts))
        {
            string relative = RelativeRemote(state.RemoteRoot, remote);
            if (sftp.GetAttributes(remote).Size > WorkerStaging.MaxStagedFileBytes)
            {
                sizeConflicts.Add(relative);
                continue;
            }

            using var content = new MemoryStream();
            sftp.DownloadFile(remote, content);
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
            return new WorkerWorkspaceRecoveryAnalysis([], [], [.. snapshot.LinkConflicts.Order(StringComparer.OrdinalIgnoreCase)]);
        if (snapshot.SizeConflicts.Count > 0)
            return new WorkerWorkspaceRecoveryAnalysis([], [], [.. snapshot.SizeConflicts.Order(StringComparer.OrdinalIgnoreCase)]);
        return null;
    }

    private Dictionary<string, string> HashHubFilesForRecovery() =>
        staging.EnumerateStageSourceFiles().ToDictionary(staging.HubRelativePath, HashFile, StringComparer.OrdinalIgnoreCase);

    private async Task ApplyRecoveredFilesAsync(
        IReadOnlyList<string> filesToApply,
        Dictionary<string, byte[]> remoteBytes,
        CancellationToken cancellationToken)
    {
        foreach (string relative in filesToApply)
        {
            string local = files.SafeHubPath(relative);
            if (LinkedPaths.HasLinkedPathComponent(setup.HubRoot, local))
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
        staging.EnumerateStageSourceFiles().ToDictionary(staging.HubRelativePath, StringComparer.OrdinalIgnoreCase);

    private void RestageRemoteFromHub(Dictionary<string, string> currentHub, CancellationToken cancellationToken)
    {
        foreach (string remote in files.EnumerateRemoteFiles(state.RemoteRoot).ToArray())
        {
            string relative = RelativeRemote(state.RemoteRoot, remote);
            if (!currentHub.ContainsKey(relative)) connection.Sftp!.DeleteFile(remote);
        }

        foreach ((string relative, string source) in currentHub)
        {
            cancellationToken.ThrowIfCancellationRequested();
            staging.CopyHubFileToWorker(relative, source);
        }
    }

    private void RecordStagedSnapshot(Dictionary<string, string> currentHub)
    {
        state.StagedFiles.Clear();
        state.BaselineHashes.Clear();
        foreach ((string relative, string source) in currentHub)
        {
            state.StagedFiles.Add(relative);
            state.BaselineHashes[relative] = HashFile(source);
        }
    }
}
