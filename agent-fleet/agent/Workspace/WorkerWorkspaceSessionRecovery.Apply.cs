namespace AgentFleet;

/// <summary>
/// Applies the recovered worker files: restages the remote folder from the hub copy and records the staged
/// snapshot.
/// </summary>
internal sealed partial class WorkerWorkspaceSession
{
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
}
