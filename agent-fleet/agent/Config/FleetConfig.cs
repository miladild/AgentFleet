namespace AgentFleet;

/// <summary>
/// How long the durable record keeps chats. The record holds everything the assistant saw,
/// including file contents it read, so old chats are worth deleting on a schedule.
/// </summary>
/// <param name="DeleteAfterDays">
/// Delete a chat and its record once nothing has happened in it for this many days. Missing or 0
/// means keep everything. A chat an unfinished plan runs in is never deleted.
/// </param>
internal sealed record FleetHistoryConfig(int? DeleteAfterDays = null);

/// <summary>
/// The fleet's own runtime configuration - which machines/models exist, what each is
/// for, which tools are on, and the current mode/plan-mode toggles - as data, not
/// hardcoded C#. Backed by a JSON file (see FleetConfigStore) so it can be edited by
/// hand or from the web UI without a rebuild. A save through PUT /api/fleet-config
/// applies at once (the router and the tool registry are rebuilt, the rest is read per
/// request or per cleanup, and the sandbox is swapped); a hand edit to the file applies at startup.
/// </summary>
internal sealed record FleetConfig(
    string TriageModel,
    string Mode,
    bool PlanModeEnabled,
    IReadOnlyList<FleetNodeConfig> Nodes,
    IReadOnlyDictionary<string, FleetToolConfig> Tools,
    IReadOnlyDictionary<string, FleetMcpServerConfig>? McpServers = null,
    FleetSandboxConfig? Sandbox = null,
    FleetHistoryConfig? History = null,
    IReadOnlyDictionary<string, FleetCustomToolConfig>? CustomTools = null,
    string? NotifyUrl = null,
    FleetLabConfig? Lab = null,
    FleetChatApprovalConfig? ChatApprovals = null,
    FleetWeeklyProbeConfig? WeeklyProbe = null,
    FleetPlanConfig? Plan = null)
{
    public const int MaxHistoryDays = 3650;

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, FleetMcpServerConfig> McpServerMap =>
        McpServers ?? new Dictionary<string, FleetMcpServerConfig>(StringComparer.Ordinal);

    /// <summary>Without a chatApprovals block, command and HTTP tools ask before running.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FleetChatApprovalConfig ChatApprovalSettings => (ChatApprovals ?? new FleetChatApprovalConfig(Mode: "risky")).Resolved();

    /// <summary>What applies when the file has no weeklyProbe block: the weekly measurement is off.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FleetWeeklyProbeConfig WeeklyProbeSettings => WeeklyProbe ?? new FleetWeeklyProbeConfig();

    /// <summary>Tools made from commands in the Config panel (see CustomTools.cs).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, FleetCustomToolConfig> CustomToolMap =>
        CustomTools ?? new Dictionary<string, FleetCustomToolConfig>(StringComparer.Ordinal);

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> WebFetchAllowedInternalHosts =>
        Tools.TryGetValue("webFetch", out FleetToolConfig? webFetch) && webFetch is not null
            ? webFetch.AllowedInternalHosts ?? []
            : [];

    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> WebFetchAllowedHosts =>
        Tools.TryGetValue("webFetch", out FleetToolConfig? webFetch) && webFetch is not null
            ? webFetch.AllowedHosts ?? []
            : [];

    public bool IsToolEnabled(string name) =>
        !Tools.TryGetValue(name, out FleetToolConfig? tool) || tool.Enabled;
}

internal sealed record FleetPlanConfig(string? TestWriterNode = null);

internal sealed record FleetLabConfig(double MinSpeedFraction = 0.70, double FullFitShare = 0.90, double ConstrainedSpeedFraction = 0.80);
