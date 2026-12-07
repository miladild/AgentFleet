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
}
