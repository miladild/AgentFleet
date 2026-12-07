namespace AgentFleet;

/// <summary>
/// The file-hash baseline taken when a step's workspace is staged on a worker machine, kept so the files the worker changed
/// can be told apart afterwards.
/// </summary>
internal interface IWorkerBaselineStore
{
    /// <summary>Saves the baseline hashes for one attempt of a step.</summary>
    void SaveWorkerBaseline(string planId, int stepId, int attempt, string machine, IReadOnlyDictionary<string, string> hashes);

    /// <summary>Reads the baseline saved for one attempt, or null when there is none or it cannot be read.</summary>
    WorkerWorkspaceBaseline? GetWorkerBaseline(string planId, int stepId, int attempt);

    /// <summary>Deletes the baseline of one attempt once it is no longer needed.</summary>
    void DeleteWorkerBaseline(string planId, int stepId, int attempt);
}
