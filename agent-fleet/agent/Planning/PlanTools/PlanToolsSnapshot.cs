namespace AgentFleet;

// Snapshots of the project's work before and after an attempt, and putting the work back to a snapshot.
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
    /// The files git sees as changed or new (not ignored) before an attempt, with their contents. Measured: a model on
    /// its last round ran `git checkout HEAD -- src/server/marketHours.ts` and threw away its own step's work; nothing
    /// is committed between steps, so `git checkout -- .`, `git stash` or `git clean` would throw away every earlier
    /// step's. Null outside a git working tree or when git is missing.
    /// </summary>
    internal async Task<WorkSnapshot?> SnapshotWorkAsync(PlanRecord plan, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !Directory.Exists(plan.WorkingDirectory))
        {
            return null;
        }

        try
        {
            if (await GitStateAsync(plan.WorkingDirectory, cancellationToken) is not { } state)
            {
                return null;
            }

            var files = new Dictionary<string, byte[]>(PathComparer);
            var untracked = new HashSet<string>(PathComparer);
            var deleted = new HashSet<string>(PathComparer);
            var uncaptured = new HashSet<string>(PathComparer);
            long total = 0;
            foreach (GitEntry entry in state.Entries)
            {
                if (entry.Deleted)
                {
                    deleted.Add(entry.FullPath);
                    continue;
                }

                if (entry.Untracked)
                {
                    untracked.Add(entry.FullPath);
                }

                var info = new FileInfo(entry.FullPath);
                if (!info.Exists)
                {
                    continue;
                }

                if (info.Length <= MaxSnapshotFileBytes && total + info.Length <= MaxSnapshotBytes)
                {
                    files[entry.FullPath] = await File.ReadAllBytesAsync(entry.FullPath, cancellationToken);
                    total += info.Length;
                }
                else
                {
                    uncaptured.Add(entry.FullPath);
                }
            }

            return new WorkSnapshot(state.Head, files, untracked, deleted, uncaptured);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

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

            string[] unfinished = plan.Steps
                .Where(step => !step.IsDone)
                .SelectMany(step => FleetPlanContext.DeclaredPaths(plan, step))
                .ToArray();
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
                restored.Add(RelativeTo(plan.WorkingDirectory, path));
            }

            return restored;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }

    /// <summary>
    /// Puts the project's changed and new files back to a snapshot taken earlier in the same run: every file the snapshot
    /// held gets its contents again, a file that is changed or new now but was not then goes back to what git has committed
    /// (or is removed when git does not track it), and a tracked file deleted since comes back. Used to undo a round that
    /// left the step worse than its best round, so it does not touch HEAD, the index of anything git was not already
    /// tracking, or a path behind a link. Refuses (and changes nothing) when git cannot say what the project looks like or
    /// HEAD moved since the snapshot.
    /// </summary>
    internal async Task<WorkRestore> RestoreToSnapshotAsync(PlanRecord plan, WorkSnapshot target, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !Directory.Exists(plan.WorkingDirectory))
        {
            return new WorkRestore([], [], "the project folder is not there");
        }

        try
        {
            if (await GitStateAsync(plan.WorkingDirectory, cancellationToken) is not { } state)
            {
                return new WorkRestore([], [], "git could not say what the project looks like now");
            }

            if (!string.Equals(state.Head, target.Head, StringComparison.Ordinal))
            {
                return new WorkRestore([], [], "the repository was committed to since the checkpoint");
            }

            var restored = new List<string>();
            var left = new List<string>();
            await RestoreSnapshotFilesAsync(state, target, plan.WorkingDirectory, restored, left, cancellationToken);
            await RestoreChangedSinceSnapshotAsync(state, target, plan.WorkingDirectory, restored, left, cancellationToken);
            RemoveFilesDeletedAtSnapshot(state, target, plan.WorkingDirectory, restored);
            return new WorkRestore(restored.Order(StringComparer.OrdinalIgnoreCase).ToArray(), left.Order(StringComparer.OrdinalIgnoreCase).ToArray());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new WorkRestore([], [], $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    // Writes back each file the snapshot held, unless it is already as the snapshot had it; a file behind a link is left alone.
    private static async Task RestoreSnapshotFilesAsync(GitState state, WorkSnapshot target, string workingDirectory,
        List<string> restored, List<string> left, CancellationToken cancellationToken)
    {
        // What the snapshot held, as it held it.
        foreach ((string path, byte[] contents) in target.Files)
        {
            if (LinkedPaths.HasLinkedPathComponent(state.Root, path))
            {
                left.Add(ShownPath(workingDirectory, path));
                continue;
            }

            if (File.Exists(path) && new FileInfo(path).Length == contents.Length &&
                (await File.ReadAllBytesAsync(path, cancellationToken)).AsSpan().SequenceEqual(contents))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, contents, cancellationToken);
            restored.Add(ShownPath(workingDirectory, path));
        }
    }

    // Undoes what changed, appeared or disappeared since the snapshot: new files are removed, tracked files are checked out again from HEAD.
    private async Task RestoreChangedSinceSnapshotAsync(GitState state, WorkSnapshot target, string workingDirectory,
        List<string> restored, List<string> left, CancellationToken cancellationToken)
    {
        // What is changed, new or gone now and was not then.
        foreach (GitEntry entry in state.Entries)
        {
            if (target.Files.ContainsKey(entry.FullPath) || target.Deleted.Contains(entry.FullPath))
            {
                continue;
            }

            if (target.Uncaptured.Contains(entry.FullPath) || LinkedPaths.HasLinkedPathComponent(state.Root, entry.FullPath))
            {
                left.Add(ShownPath(workingDirectory, entry.FullPath));
                continue;
            }

            if (entry.Untracked)
            {
                // Created after the snapshot, so it did not exist then.
                if (File.Exists(entry.FullPath))
                {
                    File.Delete(entry.FullPath);
                    restored.Add(ShownPath(workingDirectory, entry.FullPath));
                }

                continue;
            }

            // A tracked file, modified or deleted since: at the snapshot it was as committed.
            string result = await _runCommand($"git checkout HEAD -- \"{entry.Relative}\"", state.Root, cancellationToken);
            if (result.StartsWith("Exit code: 0", StringComparison.Ordinal))
            {
                restored.Add(ShownPath(workingDirectory, entry.FullPath));
            }
            else
            {
                left.Add(ShownPath(workingDirectory, entry.FullPath));
            }
        }
    }

    // Removes a tracked file the snapshot had deleted, if it is back since, so the deletion holds.
    private static void RemoveFilesDeletedAtSnapshot(GitState state, WorkSnapshot target, string workingDirectory, List<string> restored)
    {
        // A tracked file the snapshot had deleted and that is back since.
        foreach (string path in target.Deleted)
        {
            if (File.Exists(path) && !LinkedPaths.HasLinkedPathComponent(state.Root, path))
            {
                File.Delete(path);
                restored.Add(ShownPath(workingDirectory, path));
            }
        }
    }

    // A path as the restore report shows it: relative to the project, with forward slashes.
    private static string ShownPath(string workingDirectory, string path) => RelativeTo(workingDirectory, path).Replace('\\', '/');

    // The files git sees as changed or new before the call against the same files after it, and the ones it deleted. Empty
    // when git could not tell (see PlanTools.SnapshotWorkAsync).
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
