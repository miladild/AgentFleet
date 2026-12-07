namespace AgentFleet;

/// <summary>Removes the files a test run left behind in a plan's project folder.</summary>
internal sealed class PlanLeftoverCleaner
{
    private readonly PlanGitRepository _git;
    private readonly Func<string, string?, CancellationToken, Task<string>> _runCommand;

    /// <summary>Creates the cleaner over the git queries and the command runner.</summary>
    public PlanLeftoverCleaner(PlanGitRepository git, Func<string, string?, CancellationToken, Task<string>> runCommand)
    {
        _git = git;
        _runCommand = runCommand;
    }

    /// <summary>
    /// Removes the files a test run created in the project folder (see TestRunLeftovers), given the untracked files listed before the run.
    /// The listing and the removal run where the current worker scope says: the worker's copy when the run was on a worker, the hub's
    /// folder otherwise. The project's own delete refuses frozen test files and non-empty folders.
    /// </summary>
    internal async Task<LeftoverRemoval> RemoveTestRunLeftoversAsync(string workingDirectory, IReadOnlyList<string>? before, IReadOnlyList<string> plannedPaths, CancellationToken cancellationToken)
    {
        IReadOnlyList<string>? after = await _git.UntrackedFilesAsync(workingDirectory, cancellationToken);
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
        string? trackedListing = PlanGitRepository.Stdout(await _runCommand("git -c core.quotepath=false ls-files -z", workingDirectory, cancellationToken));
        if (PlanGitRepository.SplitNames(trackedListing) is not { } tracked)
        {
            return new LeftoverRemoval([], "The tracked files could not be listed, so none is removed.");
        }

        var trackedPaths = new HashSet<string>(tracked, PathComparison.Comparer);
        string[] removable = [.. plan.Remove.Where(file => !trackedPaths.Contains(file))];
        IReadOnlyList<string> removed = await TestRunLeftovers.RemoveAsync(workingDirectory, removable, before!,
            WorkspaceTools.DeleteLeftoverBatchAsync, cancellationToken);
        return new LeftoverRemoval(removed, null);
    }
}
