using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Creates isolated per-plan copies on a selected, explicitly configured worker.</summary>
internal sealed class WorkerWorkspaceManager(FleetOptions fleet, ILogger logger, TimeSpan commandTimeout, string? syncRecordDirectory = null) : IWorkerWorkspaceManager
{
    // What each worker's copy of a plan held when it was last synced to the hub (file -> hash). A session lasts one round,
    // so this is how the next staging knows that a worker file nobody touched since that sync holds no unsynced work, even
    // when the hub has moved on (the runner rolled a round back, or the user edited the project).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> _lastSynced =
        new(StringComparer.OrdinalIgnoreCase);

    // The same record, kept in a small file per plan and machine in the plans folder, so a backend restart (a deploy) does not
    // leave a plan unable to stage. Null means no file: the record lives only in memory, as it always did.
    private readonly string? _syncRecordDirectory = syncRecordDirectory;
    private readonly object _syncRecordLock = new();

    /// <summary>
    /// The test files that every accepted tests step of the plan froze, in the order the steps were accepted.
    /// </summary>
    internal static IReadOnlyList<PlanFrozenTestFile> FrozenFilesOf(PlanRecord plan) =>
        (plan.FrozenTests ?? []).SelectMany(set => set.Files).ToArray();

    /// <summary>
    /// A coding worker that can hold a step's workspace: not the hub, not a vision machine, and with a workspace configured.
    /// </summary>
    internal static bool IsWorkspaceWorker(FleetNodeDefinition node, string tier) =>
        !node.Vision && !string.Equals(node.Name, "hub", StringComparison.OrdinalIgnoreCase) &&
        node.Workspace is not null && string.Equals(node.Tier, tier, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A tier with no such worker borrows the nearest tier's worker for its files and checks; its own model still does the work.
    /// </summary>
    internal static bool HasOwnWorkspaceWorker(IEnumerable<FleetNodeDefinition> nodes, string tier) =>
        nodes.Any(node => IsWorkspaceWorker(node, tier));

    /// <summary>
    /// Stages the plan's project on the chosen worker and returns a session that works inside it. Throws when the machine is not a configured coding worker or has no workspace.
    /// </summary>
    public async Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken)
    {
        FleetNodeDefinition node = fleet.Nodes.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, machine, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"Worker workspace unavailable: machine '{machine}' is not configured.");
        if (string.Equals(node.Name, "hub", StringComparison.OrdinalIgnoreCase) || node.Vision)
            throw new InvalidOperationException($"Worker workspace unavailable: '{machine}' is not a coding worker; plan work must run on a configured worker machine.");
        // A machine of another tier serves only as the borrowed worker: the step's tier has no workspace worker of its own.
        if (!string.Equals(node.Tier, step.Tier, StringComparison.OrdinalIgnoreCase) && HasOwnWorkspaceWorker(fleet.Nodes, step.Tier))
            throw new InvalidOperationException($"Worker workspace unavailable: '{machine}' is configured for the {node.Tier ?? "unspecified"} tier, not this step's approved {step.Tier} tier.");
        FleetWorkerWorkspaceConfig config = node.Workspace
            ?? throw new InvalidOperationException($"Worker workspace unavailable: machine '{machine}' has no worker workspace configured. Configure a dedicated low-privilege SSH account and pinned host key in Config.");
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !Directory.Exists(plan.WorkingDirectory))
        {
            throw new InvalidOperationException("Worker workspace unavailable: the plan's project folder does not exist on the hub.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var session = new WorkerWorkspaceSession(new WorkerSessionSetup(machine, config, Path.GetFullPath(plan.WorkingDirectory), commandTimeout),
            logger, PlanScopeOf(plan), onSynced: hashes => RecordSynced(plan.Id, machine, hashes));
        try
        {
            session.Connect();
            session.Stage(plan.Id, step, LastSynced(plan.Id, machine), cancellationToken);
            logger.LogInformation("Staged plan {PlanId} on worker {Machine} at {Workspace}.", plan.Id, machine, session.RemoteRoot);
            await Task.CompletedTask;
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Remembers what a worker's copy held after a sync, in memory and, when a folder is configured, on disk. A write failure is logged and ignored: the in-memory record still works for this run.
    /// </summary>
    internal void RecordSynced(string planId, string machine, IReadOnlyDictionary<string, string> hashes)
    {
        _lastSynced[$"{planId}|{machine}"] = hashes;
        if (_syncRecordDirectory is null || !PlanId.IsValid(planId)) return;

        string path = Path.Combine(_syncRecordDirectory, SyncRecordFileName(planId, machine));
        try
        {
            lock (_syncRecordLock)
            {
                JsonFile.Write(path, new Dictionary<string, string>(hashes, StringComparer.OrdinalIgnoreCase), null);
            }
        }
        catch (Exception exception) when (FileErrors.IsExpectedOrArgument(exception))
        {
            logger.LogWarning(exception, "Could not save the last sync record of plan {PlanId} on worker {Machine}; it is kept in memory only.", planId, machine);
        }
    }

    /// <summary>
    /// The record of a worker's last sync: in memory if this run made it, otherwise read back from its file after a restart.
    /// </summary>
    internal IReadOnlyDictionary<string, string>? LastSynced(string planId, string machine)
    {
        string key = $"{planId}|{machine}";
        if (_lastSynced.TryGetValue(key, out IReadOnlyDictionary<string, string>? known)) return known;
        IReadOnlyDictionary<string, string>? stored = ReadSyncRecord(planId, machine);
        return stored is null ? null : _lastSynced.GetOrAdd(key, stored);
    }

    // A missing, empty or damaged file is no record at all; reading never throws.
    private IReadOnlyDictionary<string, string>? ReadSyncRecord(string planId, string machine)
    {
        if (_syncRecordDirectory is null || !PlanId.IsValid(planId)) return null;

        string path = Path.Combine(_syncRecordDirectory, SyncRecordFileName(planId, machine));
        try
        {
            if (!File.Exists(path)) return null;
            Dictionary<string, string?>? stored = JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(path));
            return stored?
                .Where(pair => !string.IsNullOrEmpty(pair.Key) && pair.Value is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            logger.LogWarning(exception, "The last sync record of plan {PlanId} on worker {Machine} is unreadable; treating it as no record.", planId, machine);
            return null;
        }
    }

    /// <summary>
    /// One file per plan and machine. A machine name that is not a plain file name is made one, and a short hash of the original name keeps two names that would otherwise look alike apart. The extension is neither .json nor .lease, so the plan store never lists it.
    /// </summary>
    internal static string SyncRecordFileName(string planId, string machine)
    {
        string safe = Regex.Replace(machine, "[^A-Za-z0-9_-]", "_");
        if (!string.Equals(safe, machine, StringComparison.Ordinal))
            safe += "-" + Sha256Hex.Lower(machine)[..8];
        return $"{planId}.{safe}.synced";
    }

    /// <summary>
    /// Reopens a worker's session for an interrupted attempt and checks its files against the saved baseline. The session is returned only when the check finds it safe to continue.
    /// </summary>
    public async Task<WorkerWorkspaceResume> ResumeInterruptedAsync(
        PlanRecord plan,
        PlanStep step,
        WorkerWorkspaceBaseline baseline,
        CancellationToken cancellationToken)
    {
        if (!fleet.TryGetNode(baseline.Machine, out FleetNodeDefinition? node) || node.Workspace is null || node.Vision ||
            string.Equals(node.Name, "hub", StringComparison.OrdinalIgnoreCase) ||
            (!string.Equals(node.Tier, step.Tier, StringComparison.OrdinalIgnoreCase) && HasOwnWorkspaceWorker(fleet.Nodes, step.Tier)))
            throw new InvalidOperationException($"Worker workspace unavailable: {baseline.Machine} is not configured for workspace recovery.");
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !Directory.Exists(plan.WorkingDirectory))
            throw new InvalidOperationException("Worker workspace unavailable: the plan's project folder does not exist on the hub.");
        var session = new WorkerWorkspaceSession(new WorkerSessionSetup(baseline.Machine, node.Workspace, Path.GetFullPath(plan.WorkingDirectory!), commandTimeout),
            logger, PlanScopeOf(plan));
        try
        {
            session.Connect();
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string path, string hash) in baseline.Files)
            {
                if (!hashes.TryAdd(path, hash))
                    throw new InvalidDataException("The saved worker baseline contains duplicate paths.");
            }
            WorkerWorkspaceRecoveryAnalysis analysis = await session.ReconcileInterruptedAsync(plan, step, hashes, cancellationToken);
            if (!analysis.Safe)
            {
                session.Dispose();
                return new WorkerWorkspaceResume(null, analysis);
            }
            return new WorkerWorkspaceResume(session, analysis);
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs a check command on a scratch copy of the worker's project, using the step's own file contents for the files it changed.
    /// </summary>
    public Task<FailFirstCheckResult> RunScratchCheckAsync(ScratchCheckTarget target, IWorkerWorkspaceSession workspace,
        IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken) =>
        workspace is WorkerWorkspaceSession session
            ? session.RunScratchCheckAsync(overlay, command, cancellationToken)
            : throw new InvalidOperationException("The worker session cannot run a scratch check.");

    private static WorkerPlanScope PlanScopeOf(PlanRecord plan) =>
        new(FrozenFilesOf(plan), plan.ApprovedUtc ?? plan.CreatedUtc);
}
