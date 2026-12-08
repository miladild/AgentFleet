namespace AgentFleet;

/// <summary>
/// One machine as the web UI sends it in a configuration save. FleetConfigStore.MergeNode fills in what the form leaves out.
/// AttemptMinutes is sent as the form holds it, like ContextLength: null means the machine uses the fleet-wide attempt time limit.
/// </summary>
internal sealed record FleetConfigNodeUpdate(
    string Name,
    string Url,
    string Model,
    string Purpose,
    string? Tier = null,
    bool Vision = false,
    bool Fallback = false,
    int? ContextLength = null,
    string? Api = null,
    string? Caveman = null,
    string? Ponytail = null,
    FleetWorkerWorkspaceConfig? Workspace = null,
    bool ClearWorkspace = false,
    string? Thinking = null,
    string? VisionMode = null,
    FleetOllamaUpdateConfig? OllamaUpdate = null,
    bool ClearOllamaUpdate = false,
    int? AttemptMinutes = null);

