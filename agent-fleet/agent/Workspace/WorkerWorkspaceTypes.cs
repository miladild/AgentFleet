namespace AgentFleet;

/// <summary>The hash of each file as it was staged on a worker, keyed by relative path, and the machine that holds the copy.</summary>
internal sealed record WorkerWorkspaceBaseline(string Machine, Dictionary<string, string> Files);

/// <summary>What an interrupted step left on its worker: the files the worker changed, the ones safe to apply to the hub, and the conflicts that stop recovery.</summary>
internal sealed record WorkerWorkspaceRecoveryAnalysis(
    IReadOnlyList<string> ChangedFiles,
    IReadOnlyList<string> FilesToApply,
    IReadOnlyList<string> Conflicts)
{
    /// <summary>True when no conflict was found, so the recovered files can be applied.</summary>
    public bool Safe => Conflicts.Count == 0;
}

/// <summary>A staged worker project that one plan step edits through; it is synced to the hub and refreshed from it.</summary>
internal interface IWorkerWorkspaceSession : IDisposable
{
    /// <summary>The worker machine that holds the staged project.</summary>
    string Machine { get; }

    /// <summary>The worker's platform name, such as windows or linux, which decides how commands are wrapped for it.</summary>
    string Platform { get; }

    /// <summary>How long one command on the worker may run before it is stopped.</summary>
    TimeSpan CommandTimeout { get; }

    /// <summary>Reports whether the worker answers a short remote echo, so a dropped link can be told apart from a slow command.</summary>
    Task<bool> AnswersAsync(CancellationToken cancellationToken);

    /// <summary>A short fingerprint of the staged baseline; it changes whenever the set of staged file hashes changes.</summary>
    string SnapshotId();

    /// <summary>A copy of the staged baseline: the hash of each file by relative path.</summary>
    Dictionary<string, string> BaselineHashes();

    /// <summary>Makes this session the current worker workspace for the calling code until the returned value is disposed.</summary>
    IDisposable Enter();

    /// <summary>Copies the files the worker changed back to the hub project, refusing to overwrite edits made on the hub during the attempt.</summary>
    Task SyncToHubAsync(CancellationToken cancellationToken);

    /// <summary>Uploads the hub project's files to the worker and records them as the new baseline.</summary>
    Task RefreshFromHubAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Like <see cref="RefreshFromHubAsync"/>, for a caller that has just synced and ran nothing on the worker since: only the hub
    /// files that differ from what the sync found on the worker are uploaded. A session that cannot tell uploads everything.
    /// </summary>
    Task RefreshChangedFromHubAsync(CancellationToken cancellationToken) => RefreshFromHubAsync(cancellationToken);

    /// <summary>Reopens the connection to the worker after it dropped.</summary>
    Task ReconnectAsync(CancellationToken cancellationToken);

    /// <summary>Puts back the frozen test files this session holds and returns their paths; a session without any returns an empty list.</summary>
    Task<IReadOnlyList<string>> RestoreFrozenTestsAsync(CancellationToken cancellationToken);
}

/// <summary>Raised when a command on a worker runs past its timeout; it keeps what the command printed so far.</summary>
internal sealed class WorkerCommandTimeoutException(string message, Exception innerException, string? partialOutput = null)
    : TimeoutException(message, innerException)
{
    /// <summary>What the command printed before it was killed (the newest part, capped), or null when the transport did not keep it.</summary>
    public string? PartialOutput { get; } = partialOutput;
}

/// <summary>Raised when a path or command aimed at a worker is refused, for example because it leaves the staged project.</summary>
internal sealed class WorkerPathRefusedException(string message) : Exception(message);

/// <summary>Stages plan steps on workers, recovers interrupted steps and runs scratch checks on a worker copy.</summary>
internal interface IWorkerWorkspaceManager
{
    /// <summary>Copies the hub project to the step's worker and returns the session that edits it.</summary>
    Task<IWorkerWorkspaceSession> StageAsync(WorkerStepScope scope, string machine, CancellationToken cancellationToken);

    /// <summary>Reconciles the worker copy an interrupted step left behind with the hub; the session is null when recovery found conflicts.</summary>
    Task<WorkerWorkspaceResume> ResumeInterruptedAsync(WorkerStepScope scope, WorkerWorkspaceBaseline baseline, CancellationToken cancellationToken);

    /// <summary>Runs a check command on a scratch copy of the worker project with the overlay files applied.</summary>
    Task<FailFirstCheckResult> RunScratchCheckAsync(ScratchCheckTarget target, IWorkerWorkspaceSession workspace,
        IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken);
}

/// <summary>The outcome of a check run on a worker: its exit code, its output, how long it took, and whether it was stopped for running too long.</summary>
internal sealed record FailFirstCheckResult(int ExitCode, string Output, double DurationSeconds, bool TimedOut = false);

/// <summary>The result of resuming an interrupted step: the reusable session (null when recovery was unsafe) and the analysis behind it.</summary>
internal sealed record WorkerWorkspaceResume(IWorkerWorkspaceSession? Session, WorkerWorkspaceRecoveryAnalysis Analysis);

/// <summary>File operations the workspace code uses, kept behind an interface so tests can supply an in-memory copy.</summary>
internal interface IWorkerWorkspaceFileAccess
{
    /// <summary>Reports whether a file exists at the path.</summary>
    bool Exists(string path);

    /// <summary>Reads a file as text.</summary>
    Task<string> ReadTextAsync(string path, CancellationToken cancellationToken);

    /// <summary>Creates a folder and any missing parents.</summary>
    void CreateDirectoryTree(string path);

    /// <summary>Writes text to a file, replacing its content.</summary>
    Task WriteTextAsync(string path, string content, CancellationToken cancellationToken);

    /// <summary>Runs one command on the worker and returns what it printed. A file layer that cannot do this says so.</summary>
    Task<string> RunRemoteAsync(string command, CancellationToken cancellationToken) =>
        throw new NotSupportedException("The in-memory file layer cannot run a command.");
}
