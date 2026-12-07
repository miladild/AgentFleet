namespace AgentFleet;

/// <summary>Reads what an interrupted step left on the worker and brings the part that is safe to apply back to the hub.</summary>
internal sealed partial class WorkerWorkspaceSession
{
    /// <summary>
    /// Compares the worker's copy of the project with the staged baseline and the hub, applies the changes that are safe, and
    /// re-stages the hub copy so later tools see one consistent project. Nothing is applied when a conflict blocks recovery.
    /// </summary>
    internal async Task<WorkerWorkspaceRecoveryAnalysis> ReconcileInterruptedAsync(
        WorkerStepScope scope,
        IReadOnlyDictionary<string, string> baseline,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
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

    private void UseRecoveryRoot(string planId)
    {
        SetRemoteRoot(planId);
        if (!_sftp!.Exists(RemoteRoot)) throw new IOException($"Worker workspace on {Machine} is missing; its staged baseline could not be checked.");
    }

    private void SetRecoveryStepFiles(IReadOnlyList<string> stepFiles)
    {
        _stepFiles.Clear();
        foreach (string requested in stepFiles)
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
            return new WorkerWorkspaceRecoveryAnalysis([], [], [.. snapshot.LinkConflicts.Order(StringComparer.OrdinalIgnoreCase)]);
        if (snapshot.SizeConflicts.Count > 0)
            return new WorkerWorkspaceRecoveryAnalysis([], [], [.. snapshot.SizeConflicts.Order(StringComparer.OrdinalIgnoreCase)]);
        return null;
    }

    private Dictionary<string, string> HashHubFilesForRecovery() =>
        EnumerateStageSourceFiles().ToDictionary(HubRelativePath, HashFile, StringComparer.OrdinalIgnoreCase);
}
