using AgentFleet;

internal sealed record FleetModeRequest(string Mode);

internal sealed record FleetPlanModeRequest(bool Enabled);

internal sealed record SessionUpsertRequest(string? Title, System.Text.Json.JsonElement Messages);

internal sealed record PlanSubmitRequest(
    string? Title,
    string? Goal,
    string? WorkingDirectory,
    System.Text.Json.JsonElement? Steps,
    System.Text.Json.JsonElement? Assumptions = null,
    System.Text.Json.JsonElement? OpenQuestions = null,
    System.Text.Json.JsonElement? Risks = null,
    string? Source = null,
    string? ContextId = null,
    bool Approve = false,
    bool DryRun = false);

internal sealed record McpTestRequest(string? Name, FleetMcpServerConfig Server);

internal sealed record ContextDecisionRequest(string Text, string? Reason = null, string? Category = null);

internal sealed record ContextCleanupRequest(int OlderThanDays);

internal sealed record ContextFeedbackRequest(string? Rating, string? MessageId, string? Excerpt);

internal sealed record ModelPullRequest(string Url, string? Model);

internal sealed record FitProbeRequest(string? Node, bool Force = false, bool ConfirmHub = false);

internal sealed record ToolRunRequest(string? Name, System.Text.Json.JsonElement? Arguments);

internal sealed record CustomToolTestRequest(string? Name, FleetCustomToolConfig Tool, IReadOnlyDictionary<string, string?>? Arguments);

internal sealed record McpImportRequest(string? Path, IReadOnlyList<string>? Names);

internal sealed record SandboxKeyRequest(string? Path);

internal sealed record SandboxKeyInstallRequest(string Host, int? Port, string User, string Password, string? KeyPath, string? HostKey);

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
    bool ClearOllamaUpdate = false);

internal sealed record FleetConfigUpdateRequest(
    string? TriageModel,
    IReadOnlyList<FleetConfigNodeUpdate>? Nodes,
    IReadOnlyDictionary<string, bool>? Tools,
    IReadOnlyDictionary<string, FleetMcpServerConfig>? McpServers = null,
    FleetHistoryConfig? History = null,
    IReadOnlyDictionary<string, FleetCustomToolConfig>? CustomTools = null,
    FleetChatApprovalConfig? ChatApprovals = null,
    FleetWeeklyProbeConfig? WeeklyProbe = null,
    FleetPlanConfig? Plan = null,
    string? IfVersion = null);

internal sealed record FleetConfigContextUpdateRequest(int? ContextLength, string? IfVersion = null);

internal sealed record OllamaModelsResponse(IReadOnlyList<OllamaModelSummary>? Models);

internal sealed record OllamaModelSummary(string? Name, long Size);
