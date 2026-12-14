namespace AgentFleet;

/// <summary>Finds the chat dataset file behind a dataset id. The dataset store implements it.</summary>
internal interface IModelLabDatasets
{
    /// <summary>The absolute Windows path of the dataset's JSONL file, or null when no dataset has that id.</summary>
    string? PathFor(string datasetId);
}
