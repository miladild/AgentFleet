namespace AgentFleet;

// Putting the project back to a snapshot taken earlier in the same run.
internal sealed partial class PlanTools
{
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
            await RestoreSnapshotFilesAsync(new RestoreScope(state, target, plan.WorkingDirectory), restored, left, cancellationToken);
            WorkRestore changed = await RestoreChangedSinceSnapshotAsync(state, target, plan.WorkingDirectory, cancellationToken);
            restored.AddRange(changed.Restored);
            left.AddRange(changed.Left);
            RemoveFilesDeletedAtSnapshot(state, target, plan.WorkingDirectory, restored);
            return new WorkRestore(restored.Order(StringComparer.OrdinalIgnoreCase).ToArray(), left.Order(StringComparer.OrdinalIgnoreCase).ToArray());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new WorkRestore([], [], $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    // Writes back each file the snapshot held, unless it is already as the snapshot had it; a file behind a link is left alone.
    private static async Task RestoreSnapshotFilesAsync(RestoreScope scope, List<string> restored, List<string> left,
        CancellationToken cancellationToken)
    {
        // What the snapshot held, as it held it.
        foreach ((string path, byte[] contents) in scope.Target.Files)
        {
            if (LinkedPaths.HasLinkedPathComponent(scope.State.Root, path))
            {
                left.Add(ShownPath(scope.WorkingDirectory, path));
                continue;
            }

            if (File.Exists(path) && new FileInfo(path).Length == contents.Length &&
                (await File.ReadAllBytesAsync(path, cancellationToken)).AsSpan().SequenceEqual(contents))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, contents, cancellationToken);
            restored.Add(ShownPath(scope.WorkingDirectory, path));
        }
    }

    // Undoes what changed, appeared or disappeared since the snapshot: new files are removed, tracked files are checked out again from HEAD.
    private async Task<WorkRestore> RestoreChangedSinceSnapshotAsync(GitState state, WorkSnapshot target, string workingDirectory,
        CancellationToken cancellationToken)
    {
        var restored = new List<string>();
        var left = new List<string>();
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
            }
            else if (entry.Untracked)
            {
                // Created after the snapshot, so it did not exist then.
                if (File.Exists(entry.FullPath))
                {
                    File.Delete(entry.FullPath);
                    restored.Add(ShownPath(workingDirectory, entry.FullPath));
                }
            }
            else
            {
                // A tracked file, modified or deleted since: at the snapshot it was as committed.
                bool checkedOut = await CheckOutHeadVersionAsync(state.Root, entry.Relative, cancellationToken);
                (checkedOut ? restored : left).Add(ShownPath(workingDirectory, entry.FullPath));
            }
        }

        return new WorkRestore(restored, left);
    }

    // Checks a tracked file out of HEAD again; false when git refused.
    private async Task<bool> CheckOutHeadVersionAsync(string root, string relative, CancellationToken cancellationToken)
    {
        string result = await _runCommand($"git checkout HEAD -- \"{relative}\"", root, cancellationToken);
        return result.StartsWith("Exit code: 0", StringComparison.Ordinal);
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
}
