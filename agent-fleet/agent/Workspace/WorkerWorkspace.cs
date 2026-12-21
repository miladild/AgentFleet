using static AgentFleet.WorkerPathRules;

namespace AgentFleet;

/// <summary>
/// An SSH/SFTP session for one plan attempt. Paths exposed to tools are confined to its staged project; shell
/// commands run as the configured worker account, whose OS permissions must be limited to its own workspace.
/// The session coordinates its collaborators (connection, staging, hub sync, recovery, leftover removal and scratch checks)
/// and holds the gate that keeps their file operations one at a time.
/// </summary>
internal sealed partial class WorkerWorkspaceSession : IWorkerWorkspaceSession, IEditCheckFiles, IWorkspaceTools
{
    private readonly FleetWorkerWorkspaceConfig _config;
    private readonly string _hubRoot;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IWorkerWorkspaceFileAccess? _fileAccess;
    private readonly IReadOnlyList<PlanFrozenTestFile> _frozenFiles;
    private readonly WorkerStagedState _state;
    private readonly WorkerConnection _connection;
    private readonly WorkerRemoteFiles _files;
    private readonly WorkerStaging _staging;
    private readonly WorkerHubSync _hubSync;
    private readonly WorkerRecovery _recovery;
    private readonly WorkerLeftovers _leftovers;
    private readonly WorkerScratchCheck _scratchCheck;
    private readonly FileTools _fileTools;
    private bool _disposed;

    /// <summary>Creates the session for one plan attempt on one worker; nothing is connected until it is used.</summary>
    internal WorkerWorkspaceSession(WorkerSessionSetup setup, ILogger logger, WorkerPlanScope? scope = null,
        Action<IReadOnlyDictionary<string, string>>? onSynced = null, IWorkerWorkspaceFileAccess? fileAccess = null)
    {
        _fileAccess = fileAccess;
        _frozenFiles = scope?.FrozenFiles ?? [];
        Machine = setup.Machine;
        _config = setup.Config;
        _hubRoot = setup.HubRoot;
        _logger = logger;
        CommandTimeout = setup.CommandTimeout;
        _state = new WorkerStagedState(JoinRemote(_config.Root.TrimEnd('/'), "agentfleet", "plans", "workspace", SafePart(Machine), SafePart("plan")));
        _connection = new WorkerConnection(Machine, _config, CommandTimeout);
        _files = new WorkerRemoteFiles(_connection, _config.Platform, _hubRoot, _state, fileAccess, JoinRemote(_config.Root.TrimEnd('/'), "agentfleet"));
        _staging = new WorkerStaging(setup, _connection, _files, _state, logger, _frozenFiles);
        _hubSync = new WorkerHubSync(setup, _connection, _files, _state, logger, scope, onSynced);
        _recovery = new WorkerRecovery(setup, _connection, _files, _staging, _state);
        _leftovers = new WorkerLeftovers(setup, _connection, _files, _state, path => FrozenRefusal(covering: true, path), Audit);
        _scratchCheck = new WorkerScratchCheck(setup, _connection, _files, _state);
        _fileTools = new FileTools(new WorkerFileStorage(new WorkerFileStorageSetup(
            Machine, _state, _connection, _files, _gate, path => FrozenRefusal(covering: false, path),
            path => FrozenRefusal(covering: true, path), Audit)));
    }

    /// <summary>The machine this session runs on.</summary>
    public string Machine { get; }
    /// <summary>The worker's operating system, as configured.</summary>
    public string Platform => _config.Platform;
    /// <summary>How long a command may run on the worker before it is ended.</summary>
    public TimeSpan CommandTimeout { get; }
    /// <summary>The folder on the worker that holds this plan attempt's staged project.</summary>
    public string RemoteRoot => _state.RemoteRoot;

    /// <summary>
    /// Tells whether a project-relative path is a file the sync and the tools may touch: not in a skipped or private folder, and not a private or secret file.
    /// </summary>
    internal static bool IsAllowedProjectFile(string relative) => AllowedRelative(relative);

    /// <summary>
    /// Opens the SFTP and SSH connections to the worker, pinned to its configured host key, and checks that the account is not an administrator.
    /// </summary>
    internal void Connect() => _connection.Connect();

    /// <summary>
    /// Closes both connections and connects again, with the same checks as the first connect.
    /// </summary>
    public Task ReconnectAsync(CancellationToken cancellationToken) => _connection.ReconnectAsync(cancellationToken);

    /// <summary>
    /// Tells whether the worker answers a short command within ten seconds. Any failure counts as no answer.
    /// </summary>
    public Task<bool> AnswersAsync(CancellationToken cancellationToken) => _connection.AnswersAsync(cancellationToken);

    /// <summary>
    /// Makes this session the worker scope until the returned value is disposed.
    /// </summary>
    public IDisposable Enter() => WorkerWorkspaceContext.Push(this);

    private void Audit(string tool) => _logger.LogInformation("Worker tool {Tool} invoked on {Machine}.", tool, Machine);

    /// <summary>
    /// Runs a shell command in a folder of the worker, with the configured timeout and a temp folder of its own, and returns its exit code and output.
    /// </summary>
    public async Task<string> RunCommandAsync(string command, string? workingDirectory, CancellationToken cancellationToken, string auditTool = "run_command")
    {
        string directory = _files.ResolveRemotePath(workingDirectory);
        Audit(auditTool);
        string remoteCommand = WorkerShellCommands.InDirectory(_config.Platform, directory, command);
        return (await _connection.RunStepCommandAsync(_state.RemoteRoot, remoteCommand, cancellationToken)).Output;
    }

    /// <summary>
    /// Runs a check command in a throwaway copy of the worker's project, with the given file contents laid over it. The copy is deleted afterwards, so the project itself is left as it was.
    /// </summary>
    internal Task<FailFirstCheckResult> RunScratchCheckAsync(
        IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken) =>
        _scratchCheck.RunAsync(overlay, command, cancellationToken);

    /// <summary>
    /// Runs a git command in a repository folder on the worker, through the same path as run_command.
    /// </summary>
    public Task<string> RunGitCommandAsync(string repositoryPath, string arguments, CancellationToken cancellationToken) =>
        RunCommandAsync("git " + arguments, repositoryPath, cancellationToken, "run_git_command");

    /// <summary>Fingerprints the staged baseline as the first 16 hex digits of a SHA-256 over its sorted path and hash pairs.</summary>
    public string SnapshotId() => _staging.SnapshotId();

    /// <summary>Returns a copy of the staged baseline whose path lookups ignore case, because one file can be named with different case.</summary>
    public Dictionary<string, string> BaselineHashes() => _staging.BaselineHashes();

    /// <summary>
    /// Copies the hub project into the worker's staged folder for the plan, after reconciling any files an earlier attempt left
    /// there, and records each copied file's hash as the baseline.
    /// </summary>
    internal void Stage(string planId, IReadOnlyList<string> stepFiles, IReadOnlyDictionary<string, string>? lastSynced, CancellationToken cancellationToken) =>
        _staging.Stage(planId, stepFiles, lastSynced, cancellationToken);

    /// <summary>Copies the worker's changes back to the hub; when any file conflicts with a hub-side edit, nothing from the sync is applied.</summary>
    public async Task SyncToHubAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await _hubSync.SyncToHubAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Uploads every hub file up to the size limit to the worker and records it as the new baseline; larger files are skipped.</summary>
    public Task RefreshFromHubAsync(CancellationToken cancellationToken) => RefreshAsync(changedOnly: false, cancellationToken);

    /// <summary>Uploads only the hub files that differ from what the sync just before found on the worker (see <see cref="WorkerHubSync.RefreshFromHub"/>).</summary>
    public Task RefreshChangedFromHubAsync(CancellationToken cancellationToken) => RefreshAsync(changedOnly: true, cancellationToken);

    private async Task RefreshAsync(bool changedOnly, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            _hubSync.RefreshFromHub(changedOnly, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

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
            return await _recovery.ReconcileInterruptedAsync(scope, baseline, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Removes files, then folders that are empty, in the worker's copy of the project; see <see cref="WorkerLeftovers.DeleteLeftoverBatchAsync"/>.
    /// Returns the files that were removed, as the hub paths that were passed in.
    /// </summary>
    public Task<IReadOnlyList<string>> DeleteLeftoverBatchAsync(IReadOnlyList<string> files, IReadOnlyList<string> folders, CancellationToken cancellationToken) =>
        _leftovers.DeleteLeftoverBatchAsync(files, folders, cancellationToken);

    /// <summary>
    /// Closes the connections and the gate. Calling it again does nothing.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _connection.Dispose();
        _gate.Dispose();
    }
}
