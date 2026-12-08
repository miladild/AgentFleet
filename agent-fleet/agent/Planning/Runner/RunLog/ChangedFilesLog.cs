namespace AgentFleet;

/// <summary>
/// Writes the files changed by a plan's run into its run log.
/// </summary>
internal sealed class ChangedFilesLog
{
    private readonly IPlanRunLog _store;
    private readonly PlanGitRepository _git;
    private readonly ILogger _logger;

    /// <summary>
    /// Creates the log writer over the store, the plan tools that ask git for the changed files, and the logger.
    /// </summary>
    public ChangedFilesLog(IPlanRunLog store, PlanGitRepository git, ILogger logger)
    {
        _store = store;
        _git = git;
        _logger = logger;
    }

    /// <summary>
    /// Writes git's list of changed files into the run log at the end of a run, when the project is a git repository, so the log says
    /// what the run changed. Best effort: a failure here never hides how the run ended.
    /// </summary>
    public async Task RecordAsync(string planId)
    {
        try
        {
            PlanRecord? plan = _store.Get(planId);
            string? changed = await _git.ChangedFilesAsync(plan?.WorkingDirectory, CancellationToken.None);
            if (changed is not null)
            {
                _store.AddEvent(planId,
                    RunEvents.ForPlan(RunEventKind.FilesChanged, changed.Length == 0 ? "git reports no changed files." : changed));
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not list the files changed by plan {PlanId}.", planId);
        }
    }
}
