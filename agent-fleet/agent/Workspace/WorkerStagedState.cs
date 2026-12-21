namespace AgentFleet;

/// <summary>
/// What a worker session knows about its staged project: where it lives on the worker, which files were staged, which files the step names, and the hash of each file at the last sync.
/// </summary>
internal sealed class WorkerStagedState(string remoteRoot)
{
    /// <summary>The folder on the worker that holds this plan attempt's staged project.</summary>
    public string RemoteRoot { get; set; } = remoteRoot;

    /// <summary>The project-relative files staged or synced.</summary>
    public HashSet<string> StagedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The project-relative paths the current step names.</summary>
    public HashSet<string> StepFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The hash of each staged file as of the last stage or sync.</summary>
    public Dictionary<string, string> BaselineHashes { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True from a sync that finished until the next refresh starts: the baseline hashes are then what the sync found on the worker.
    /// A refresh asked for only the changed files (by a caller that ran nothing on the worker after the sync) then uploads only the
    /// hub files whose hash differs. False at every other time (a new session, a failed sync), so those refreshes upload everything.
    /// </summary>
    public bool BaselineIsWorkerCopy { get; set; }
}
