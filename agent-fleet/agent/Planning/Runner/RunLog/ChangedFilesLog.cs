namespace AgentFleet;

// Writes the files changed by a plan's run into its run log.
internal sealed class ChangedFilesLog
{
    private readonly FleetPlanStore _store;
    private readonly PlanTools _tools;
    private readonly ILogger _logger;

    public ChangedFilesLog(FleetPlanStore store, PlanTools tools, ILogger logger)
    {
        _store = store;
        _tools = tools;
        _logger = logger;
    }

    // The morning question is "what did it change?". When the project is a git repository, the run
    // log ends with git's own list of changed files. Best effort: never lets a failure here hide how
    // the run ended.
    public async Task RecordAsync(string planId)
    {
        try
        {
            PlanRecord? plan = _store.Get(planId);
            string? changed = await _tools.ChangedFilesAsync(plan?.WorkingDirectory, CancellationToken.None);
            if (changed is not null)
            {
                _store.AddEvent(planId, null, null, RunEventKind.FilesChanged,
                    detail: changed.Length == 0 ? "git reports no changed files." : changed);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not list the files changed by plan {PlanId}.", planId);
        }
    }
}
