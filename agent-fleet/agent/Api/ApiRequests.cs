using AgentFleet;

/// <summary>The body of a request that sets the fleet mode.</summary>
internal sealed record FleetModeRequest(string Mode);

/// <summary>The body of a request that turns plan mode on or off.</summary>
internal sealed record FleetPlanModeRequest(bool Enabled);

/// <summary>The body of a request that saves a chat's title and messages.</summary>
internal sealed record SessionUpsertRequest(string? Title, System.Text.Json.JsonElement Messages);

/// <summary>A plan written outside the fleet, as the submit endpoint reads it. The plan review checks it before anything is saved.</summary>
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
    bool DryRun = false,
    System.Text.Json.JsonElement? Requirements = null);

/// <summary>The body of a request that tests one MCP server configuration before it is saved.</summary>
internal sealed record McpTestRequest(string? Name, FleetMcpServerConfig Server);

/// <summary>The body of a request that records a decision in a chat's durable record.</summary>
internal sealed record ContextDecisionRequest(string Text, string? Reason = null, string? Category = null);

/// <summary>The body of a request that removes saved chats older than the given number of days.</summary>
internal sealed record ContextCleanupRequest(int OlderThanDays);

/// <summary>The body of a request that records a rating for one reply in a chat.</summary>
internal sealed record ContextFeedbackRequest(string? Rating, string? MessageId, string? Excerpt);

/// <summary>The body of a request that downloads a model to the Ollama machine at the given address.</summary>
internal sealed record ModelPullRequest(string Url, string? Model);

/// <summary>The body of a request that starts a context-fit measurement on one machine, with the options to force it or confirm a hub run.</summary>
internal sealed record FitProbeRequest(string? Node, bool Force = false, bool ConfirmHub = false);

/// <summary>The body of a request that runs one tool with the given arguments.</summary>
internal sealed record ToolRunRequest(string? Name, System.Text.Json.JsonElement? Arguments);

/// <summary>The body of a request that tries a command tool definition with the arguments given.</summary>
internal sealed record CustomToolTestRequest(string? Name, FleetCustomToolConfig Tool, IReadOnlyDictionary<string, string?>? Arguments);

/// <summary>The body of a request that imports MCP servers from another app's config file, optionally only the named ones.</summary>
internal sealed record McpImportRequest(string? Path, IReadOnlyList<string>? Names);

/// <summary>The body of a request that creates the SSH key for the code sandbox, at an optional path.</summary>
internal sealed record SandboxKeyRequest(string? Path);

/// <summary>The body of a request that installs the sandbox's SSH key on a remote host with the given login.</summary>
internal sealed record SandboxKeyInstallRequest(string Host, int? Port, string User, string Password, string? KeyPath, string? HostKey);

/// <summary>The body of a request that saves the fleet configuration. A part that is left out is kept as it is; when IfVersion is given, the save is refused if the configuration changed since that version.</summary>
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
    string? IfVersion = null,
    FleetLimitsConfig? Limits = null);

/// <summary>The body of a request that changes one node's context length. When IfVersion is given, the change is refused if the configuration changed since that version.</summary>
internal sealed record FleetConfigContextUpdateRequest(int? ContextLength, string? IfVersion = null);

/// <summary>The part of an Ollama model list reply that the fleet reads.</summary>
internal sealed record OllamaModelsResponse(IReadOnlyList<OllamaModelSummary>? Models);

/// <summary>One installed model in an Ollama model list reply: its name and size.</summary>
internal sealed record OllamaModelSummary(string? Name, long Size);
