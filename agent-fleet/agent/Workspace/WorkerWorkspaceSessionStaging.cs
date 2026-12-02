using System.Text.RegularExpressions;
using Renci.SshNet;

namespace AgentFleet;

/// <summary>Copies the hub project to the worker, records the copy as the baseline, and creates the workspace's git metadata.</summary>
internal sealed partial class WorkerWorkspaceSession
{
    // Hub files above this size are not staged. A worker file above it stops staging or recovery, so it is preserved.
    private const long MaxStagedFileBytes = 20 * 1024 * 1024;

    /// <summary>Fingerprints the staged baseline as the first 16 hex digits of a SHA-256 over its sorted path and hash pairs.</summary>
    public string SnapshotId()
    {
        string contents = string.Join('\n', _baselineHashes
            .OrderBy(file => file.Key, StringComparer.Ordinal)
            .Select(file => $"{file.Key}\0{file.Value}"));
        return Sha256Hex.Lower(contents)[..16];
    }
    /// <summary>Returns a copy of the staged baseline whose path lookups ignore case, because one file can be named with different case.</summary>
    public Dictionary<string, string> BaselineHashes() => new(_baselineHashes, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Copies the hub project into the worker's staged folder for the plan, after reconciling any files an earlier attempt left
    /// there, and records each copied file's hash as the baseline.
    /// </summary>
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
