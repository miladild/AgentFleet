namespace AgentFleet;

using GitState = AgentFleet.PlanGitRepository.GitState;

/// <summary>Snapshots of the project's work before and after an attempt, and putting the work back to a snapshot.</summary>
internal sealed partial class PlanWorkSnapshots
{
    private const long MaxSnapshotFileBytes = 2_000_000;
    private const long MaxSnapshotBytes = 50_000_000;

    private readonly PlanGitRepository _git;
    private readonly IPlanReader _store;
    private readonly Func<string, string?, CancellationToken, Task<string>> _runCommand;

    /// <summary>Creates the snapshot taker over the git queries, the plan store and the command runner.</summary>
    public PlanWorkSnapshots(PlanGitRepository git, IPlanReader store, Func<string, string?, CancellationToken, Task<string>> runCommand)
    {
        _git = git;
        _store = store;
        _runCommand = runCommand;
    }

    /// <summary>
    /// After an attempt: the files of the snapshot that are gone, or back to what git has committed, and that no
    /// unfinished step names, written back as they were. A file an unfinished step names (this step's own, or one a
    /// step running beside it or after it will write) is that step's to change. When the attempt committed (HEAD moved),
    /// only deleted files come back, so nothing committed is overwritten. Returns the files put back.
    /// </summary>
    internal async Task<IReadOnlyList<string>> RestoreDiscardedWorkAsync(PlanRecord plan, WorkSnapshot? snapshot, CancellationToken cancellationToken)
    {
        if (snapshot is null || snapshot.Files.Count == 0 || string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return [];
        }

        try
        {
            if (await _git.GitStateAsync(plan.WorkingDirectory, cancellationToken) is not { } state)
            {
                return [];
            }

            return await PutBackDiscardedFilesAsync(plan.WorkingDirectory, snapshot, state, UnfinishedDeclaredPaths(plan), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }

    // The paths the steps that are not done yet declare: a restore leaves them to the step that is still to write them.
    private static string[] UnfinishedDeclaredPaths(PlanRecord plan) =>
        [.. plan.Steps
            .Where(step => !step.IsDone)
            .SelectMany(step => FleetPlanContext.DeclaredPaths(plan, step))];

    // Writes back each snapshot file the attempt discarded and no unfinished step names. Returns the paths as they are shown in the project.
    private static async Task<IReadOnlyList<string>> PutBackDiscardedFilesAsync(string workingDirectory, WorkSnapshot snapshot, GitState state,
        string[] unfinished, CancellationToken cancellationToken)
    {
        var changedNow = new HashSet<string>(state.Changed, PathComparison.Comparer);
        bool committed = !string.Equals(state.Head, snapshot.Head, StringComparison.Ordinal);

        var restored = new List<string>();
        foreach ((string path, byte[] contents) in snapshot.Files)
        {
            bool named = unfinished.Any(declared => FleetPlanContext.Names(declared, path));
            bool discarded = !File.Exists(path) || (!committed && !changedNow.Contains(path));
            if (named || !discarded)
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, contents, cancellationToken);
            restored.Add(PlanGitRepository.RelativeTo(workingDirectory, path));
        }

        return restored;
    }

    /// <summary>
    /// The files git sees as changed or new before the call against the same files after it, and the ones it deleted. Empty
    /// when git could not tell (see SnapshotWorkAsync).
    /// </summary>
    internal async Task<WorkChange> ChangedFilesSinceAsync(PlanRecord plan, WorkSnapshot? before, CancellationToken cancellationToken)
    {
        if (before is null) return new WorkChange([], null);
        PlanRecord fresh = _store.Get(plan.Id) ?? plan;
        WorkSnapshot? after = await SnapshotWorkAsync(fresh, cancellationToken);
        if (after is null) return new WorkChange([], null);

        return new WorkChange(ChangedFiles(fresh.WorkingDirectory, before, after), after);
    }

    /// <summary>The files that differ between two snapshots, and the ones deleted between them, as paths inside the project.</summary>
    internal static IReadOnlyList<string> ChangedFiles(string? workingDirectory, WorkSnapshot before, WorkSnapshot after)
    {
        StringComparer comparer = PathComparison.Comparer;
        string[] paths = [.. before.Files.Keys.Concat(after.Files.Keys).Distinct(comparer)];
        return [.. paths
            .Where(path =>
                !before.Files.TryGetValue(path, out byte[]? previous) ||
                !after.Files.TryGetValue(path, out byte[]? current) ||
                !previous.AsSpan().SequenceEqual(current))
            .Concat(after.Deleted.Where(path => !before.Deleted.Contains(path)))
            .Distinct(comparer)
            .Select(path => string.IsNullOrWhiteSpace(workingDirectory)
                ? path
                : Path.GetRelativePath(workingDirectory, path).Replace('\\', '/'))
            .Order(StringComparer.OrdinalIgnoreCase)];
    }
}
