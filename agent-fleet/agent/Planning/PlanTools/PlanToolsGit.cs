namespace AgentFleet;

/// <summary>Git queries on a plan's folder: its state, changed and untracked files, test-run leftovers and deletions to put back.</summary>
internal sealed partial class PlanTools
{
    /// <summary>
    /// Tracked files deleted while the plan runs that no step of it names, put back from git. Measured: a test a model
    /// wrote removed the project's config/watchlist.json in its cleanup, so every run of the check deleted it. Works in a
    /// git working tree only; elsewhere, and when git is missing, it does nothing. Returns the files put back.
    /// </summary>
    internal async Task<IReadOnlyList<string>> RestoreUnnamedDeletionsAsync(PlanRecord plan, CancellationToken cancellationToken)
    {
        // Worker paths have their own OS format (for example /home/agentfleet/project). The worker workspace sync
        // transfers deletions back by its staged-file manifest; comparing those paths with hub paths here would
        // incorrectly restore named worker edits from git.
        if (WorkerWorkspaceContext.Current is not null)
        {
            return [];
        }

        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !Directory.Exists(plan.WorkingDirectory))
        {
            return [];
        }

        try
        {
            string? root = Stdout(await _runCommand("git rev-parse --show-toplevel", plan.WorkingDirectory, cancellationToken))?.Trim();
            string? status = Stdout(await _runCommand("git -c core.quotepath=off status --porcelain=v1 --untracked-files=no", plan.WorkingDirectory, cancellationToken));
            if (string.IsNullOrWhiteSpace(root) || status is null)
            {
                return [];
            }

            string[] named = [.. plan.Steps.SelectMany(step => FleetPlanContext.DeclaredPaths(plan, step))];
            return await CheckOutUnnamedDeletionsAsync(plan, root, status, named, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }

    // Checks out from HEAD each deleted file in the status that no step of the plan names. Returns the files put back.
    private async Task<List<string>> CheckOutUnnamedDeletionsAsync(
        PlanRecord plan,
        string root,
        string status,
        string[] named,
        CancellationToken cancellationToken)
    {
        var restored = new List<string>();
        foreach (string line in status.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string entry = line.TrimEnd('\r');
            if (entry.Length < 4 || (entry[0] != 'D' && entry[1] != 'D') || entry.Contains(" -> ", StringComparison.Ordinal))
            {
                continue;
            }

            string relative = entry[3..].Trim().Trim('"');
            string full = Path.GetFullPath(Path.Combine(root, relative));
            if (named.Any(declared => FleetPlanContext.Names(declared, full)))
            {
                continue;
            }

            string restore = await _runCommand($"git checkout HEAD -- \"{relative}\"", root, cancellationToken);
            if (restore.StartsWith("Exit code: 0", StringComparison.Ordinal))
            {
                restored.Add(RelativeTo(plan.WorkingDirectory, full));
            }
        }

        return restored;
    }

    /// <summary>One line of git's status: the file, whether git does not track it, and whether it is deleted.</summary>
    private sealed record GitEntry(string FullPath, string Relative, bool Untracked, bool Deleted);

    private sealed record GitState(string Root, string Head, IReadOnlyList<GitEntry> Entries)
    {
        /// <summary>The full paths of the files that are changed or new (a deleted file is not one: it is not there).</summary>
        public IEnumerable<string> Changed => Entries.Where(entry => !entry.Deleted).Select(entry => entry.FullPath);
    }

    // The repository root, HEAD and every changed, new or deleted file, or null outside a git working tree.
    private async Task<GitState?> GitStateAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        string? root = Stdout(await _runCommand("git rev-parse --show-toplevel", workingDirectory, cancellationToken))?.Trim();
        string? head = Stdout(await _runCommand("git rev-parse HEAD", workingDirectory, cancellationToken))?.Trim();
        string? status = Stdout(await _runCommand("git -c core.quotepath=off status --porcelain=v1 --untracked-files=all", workingDirectory, cancellationToken));
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(head) || status is null)
        {
            return null;
        }

        var entries = new List<GitEntry>();
        foreach (string line in status.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string entry = line.TrimEnd('\r');
            if (entry.Length < 4)
            {
                continue;
            }

            // A rename lists "old -> new"; the file on disk is the new one.
            string relative = entry[3..];
            int arrow = relative.IndexOf(" -> ", StringComparison.Ordinal);
            relative = (arrow >= 0 ? relative[(arrow + 4)..] : relative).Trim().Trim('"');
            entries.Add(new GitEntry(
                Path.GetFullPath(Path.Combine(root, relative)),
                relative,
                Untracked: entry[0] == '?',
                Deleted: entry[0] == 'D' || entry[1] == 'D'));
        }

        return new GitState(root, head, entries);
    }

    /// <summary>
    /// The files in a folder that git lists as untracked and does not ignore, relative to that folder with forward slashes. Null when git
    /// cannot say (no repository, git missing, no first commit). Runs on the machine the current worker scope selects.
    /// </summary>
    internal async Task<IReadOnlyList<string>?> UntrackedFilesAsync(string? workingDirectory, CancellationToken cancellationToken)
    {
        // The same folder check the snapshot makes: a folder that is not there has no listing, and git is not asked anything.
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
        {
            return null;
        }

        try
        {
            // Git lists, from the folder it is run in, the untracked files under that folder that no ignore rule covers, with paths
            // relative to that folder. That holds on any machine, so a worker copy needs no comparison of its root with the hub's.
            // NUL separated, so a name is never quoted or escaped and one with a backslash or a quote stays what it is.
            string? listing = Stdout(await _runCommand("git -c core.quotepath=false ls-files -z --others --exclude-standard", workingDirectory, cancellationToken));
            return SplitNames(listing);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    // The names in a NUL separated listing (a name may hold a backslash, a quote or a space, so nothing else is trimmed); null when there is none.
    private static string[]? SplitNames(string? listing) =>
        listing?.Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(name => name.Length > 0).ToArray();

    /// <summary>
    /// Removes the files a test run created in the project folder (see TestRunLeftovers), given the untracked files listed before the run.
    /// The listing and the removal run where the current worker scope says: the worker's copy when the run was on a worker, the hub's
    /// folder otherwise. The project's own delete refuses frozen test files and non-empty folders.
    /// </summary>
    internal async Task<LeftoverRemoval> RemoveTestRunLeftoversAsync(string workingDirectory, IReadOnlyList<string>? before, IReadOnlyList<string> plannedPaths, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? after = await UntrackedFilesAsync(workingDirectory, cancellationToken);
        LeftoverPlan plan = TestRunLeftovers.Plan(workingDirectory, before, after, plannedPaths);
        if (plan.Fallback)
        {
            return new LeftoverRemoval([], plan.Reason);
        }

        if (plan.Remove.Count == 0)
        {
            return new LeftoverRemoval([], null);
        }

        // A file git tracks is the project's, never a leftover, whatever the untracked listing said. When the tracked files cannot be
        // listed nothing is removed.
        string? trackedListing = Stdout(await _runCommand("git -c core.quotepath=false ls-files -z", workingDirectory, cancellationToken));
        if (SplitNames(trackedListing) is not { } tracked)
        {
            return new LeftoverRemoval([], "The tracked files could not be listed, so none is removed.");
        }

        var trackedPaths = new HashSet<string>(tracked, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string[] removable = [.. plan.Remove.Where(file => !trackedPaths.Contains(file))];
        IReadOnlyList<string> removed = TestRunLeftovers.Remove(workingDirectory, removable, before!,
            path => WorkspaceTools.DeleteLeftoverFile(path).StartsWith("Deleted ", StringComparison.Ordinal));
        return new LeftoverRemoval(removed, null);
    }

    // The stdout part of a command result, or null when the command did not succeed.
    private static string? Stdout(string result)
    {
        if (!result.StartsWith("Exit code: 0", StringComparison.Ordinal))
        {
            return null;
        }

        const string StdoutMarker = "--- stdout ---";
        int start = result.IndexOf(StdoutMarker, StringComparison.Ordinal);
        string body = start < 0 ? string.Empty : result[(start + StdoutMarker.Length)..];
        int stderrAt = body.IndexOf("--- stderr ---", StringComparison.Ordinal);
        return (stderrAt >= 0 ? body[..stderrAt] : body).Trim('\r', '\n');
    }

    /// <summary>
    /// The files git sees as changed in the plan's working directory, for the run report ("what did it do
    /// to my project overnight"). Null when the folder is not a git repository or git is not available,
    /// and empty text when nothing changed. Read-only.
    /// </summary>
    public async Task<string?> ChangedFilesAsync(string? workingDirectory, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            return null;
        }

        string result;
        try
        {
            result = await _runCommand("git status --short", workingDirectory, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }

        if (!result.StartsWith("Exit code: 0", StringComparison.Ordinal))
        {
            return null;
        }

        const string StdoutMarker = "--- stdout ---";
        int start = result.IndexOf(StdoutMarker, StringComparison.Ordinal);
        string body = start < 0 ? string.Empty : result[(start + StdoutMarker.Length)..];
        int stderrAt = body.IndexOf("--- stderr ---", StringComparison.Ordinal);
        if (stderrAt >= 0)
        {
            body = body[..stderrAt];
        }

        string[] lines = body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        const int MaxLines = 60;
        return lines.Length <= MaxLines
            ? string.Join('\n', lines)
            : string.Join('\n', lines.Take(MaxLines)) + $"\n... and {lines.Length - MaxLines} more";
    }

    private static string RelativeTo(string? root, string path)
    {
        try
        {
            return root is not null && Directory.Exists(root) ? Path.GetRelativePath(root, path) : path;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException)
        {
            return path;
        }
    }
}
