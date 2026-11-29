namespace AgentFleet;

internal sealed record WorkerWorkspaceBaseline(string Machine, Dictionary<string, string> Files);

internal sealed record WorkerWorkspaceRecoveryAnalysis(
    IReadOnlyList<string> ChangedFiles,
    IReadOnlyList<string> FilesToApply,
    IReadOnlyList<string> Conflicts)
{
    public bool Safe => Conflicts.Count == 0;
}

internal interface IWorkerWorkspaceSession : IDisposable
{
    string Machine { get; }
    string Platform { get; }
    TimeSpan CommandTimeout { get; }
    Task<bool> AnswersAsync(CancellationToken cancellationToken);
    string SnapshotId();
    Dictionary<string, string> BaselineHashes();
    IDisposable Enter();
    Task SyncToHubAsync(CancellationToken cancellationToken);
    Task RefreshFromHubAsync(CancellationToken cancellationToken);
    Task ReconnectAsync(CancellationToken cancellationToken);

    // A session that does not hold frozen test files has none to put back.
    Task<IReadOnlyList<string>> RestoreFrozenTestsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
}

internal sealed class WorkerCommandTimeoutException(string message, Exception innerException, string? partialOutput = null)
    : TimeoutException(message, innerException)
{
    // What the command printed before it was killed (the newest part, capped), or null when the transport did not keep it.
    public string? PartialOutput { get; } = partialOutput;
}

internal sealed class WorkerPathRefusedException(string message) : Exception(message);

internal interface IWorkerWorkspaceManager
{
    Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken);
    Task<WorkerWorkspaceResume> ResumeInterruptedAsync(PlanRecord plan, PlanStep step, WorkerWorkspaceBaseline baseline, CancellationToken cancellationToken);
    Task<FailFirstCheckResult> RunScratchCheckAsync(PlanRecord plan, PlanStep step, string machine, IWorkerWorkspaceSession workspace,
        IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken) =>
        Task.FromException<FailFirstCheckResult>(new NotSupportedException("Scratch checks are not supported by this workspace manager."));
}

internal sealed record FailFirstCheckResult(int ExitCode, string Output, double DurationSeconds, bool TimedOut = false);

internal sealed record WorkerWorkspaceResume(IWorkerWorkspaceSession? Session, WorkerWorkspaceRecoveryAnalysis Analysis);

internal interface IWorkerWorkspaceFileAccess
{
    bool Exists(string path);
    Task<string> ReadTextAsync(string path, CancellationToken cancellationToken);
    void CreateDirectoryTree(string path);
    Task WriteTextAsync(string path, string content, CancellationToken cancellationToken);
}
