namespace AgentFleet;

/// <summary>Snapshots of the project's work before and after an attempt, and putting the work back to a snapshot.</summary>
internal sealed partial class PlanTools
{
    /// <summary>
    /// What the plan had changed or created in a git project at one moment: the files git sees as changed or new (not
    /// ignored) with their contents, and what else it takes to put the project back exactly so: which of them git did not
    /// track, which tracked files were deleted, and which changed files were too big to keep (those cannot be put back).
    /// Taken before an attempt, so the attempt cannot throw earlier work away, and after a round, as a checkpoint.
    /// </summary>
    internal sealed record WorkSnapshot(
        string Head,
        IReadOnlyDictionary<string, byte[]> Files,
        IReadOnlySet<string> Untracked,
        IReadOnlySet<string> Deleted,
        IReadOnlySet<string> Uncaptured);

    /// <summary>What putting the project back to a snapshot did.</summary>
    /// <param name="Restored">The files written back, removed or checked out again, as paths inside the project.</param>
    /// <param name="Left">Changed files it could not put back (too big to keep, or behind a link).</param>
    /// <param name="Refusal">Why nothing was done, when the project is not in a state it can reason about.</param>
    internal sealed record WorkRestore(IReadOnlyList<string> Restored, IReadOnlyList<string> Left, string? Refusal = null);

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// The text of a file as one commit holds it, or null when git cannot say (the file is not in that commit, git is missing, or the
    /// path or commit is not one this method will put on a command line).
    /// </summary>
    internal async Task<string?> ReadAtCommitAsync(PlanRecord plan, string commit, string relativePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !CommitName().IsMatch(commit) || relativePath.Length == 0 ||
            relativePath.IndexOfAny(['"', '`', '$', '%', '&', '|', ';', '<', '>', '\n', '\r', '\\']) >= 0)
        {
            return null;
        }

        try
        {
            return Stdout(await _runCommand($"git show {commit}:\"{relativePath}\"", plan.WorkingDirectory, cancellationToken));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[0-9a-fA-F]{4,64}$")]
    private static partial System.Text.RegularExpressions.Regex CommitName();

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
            if (await GitStateAsync(plan.WorkingDirectory, cancellationToken) is not { } state)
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
        plan.Steps
            .Where(step => !step.IsDone)
            .SelectMany(step => FleetPlanContext.DeclaredPaths(plan, step))
            .ToArray();

    // Writes back each snapshot file the attempt discarded and no unfinished step names. Returns the paths as they are shown in the project.
    private static async Task<IReadOnlyList<string>> PutBackDiscardedFilesAsync(string workingDirectory, WorkSnapshot snapshot, GitState state,
        string[] unfinished, CancellationToken cancellationToken)
    {
        var changedNow = new HashSet<string>(state.Changed, PathComparer);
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
            restored.Add(RelativeTo(workingDirectory, path));
        }

        return restored;
    }

    /// <summary>
    /// The files git sees as changed or new before the call against the same files after it, and the ones it deleted. Empty
    /// when git could not tell (see PlanTools.SnapshotWorkAsync).
    /// </summary>
    internal async Task<WorkChange> ChangedFilesSinceAsync(PlanRecord plan, PlanTools.WorkSnapshot? before, CancellationToken cancellationToken)
    {
        if (before is null) return new WorkChange([], null);
        PlanRecord fresh = _store.Get(plan.Id) ?? plan;
        PlanTools.WorkSnapshot? after = await SnapshotWorkAsync(fresh, cancellationToken);
        if (after is null) return new WorkChange([], null);

        StringComparer comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string[] paths = before.Files.Keys.Concat(after.Files.Keys).Distinct(comparer).ToArray();
        string[] files = paths
            .Where(path =>
                !before.Files.TryGetValue(path, out byte[]? previous) ||
                !after.Files.TryGetValue(path, out byte[]? current) ||
                !previous.AsSpan().SequenceEqual(current))
            .Concat(after.Deleted.Where(path => !before.Deleted.Contains(path)))
            .Distinct(comparer)
            .Select(path => string.IsNullOrWhiteSpace(fresh.WorkingDirectory)
                ? path
                : Path.GetRelativePath(fresh.WorkingDirectory, path).Replace('\\', '/'))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new WorkChange(files, after);
    }
}
