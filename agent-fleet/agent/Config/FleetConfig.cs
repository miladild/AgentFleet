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
    FleetPlanConfig? Plan = null,
    FleetLimitsConfig? Limits = null,
    FleetEnginesConfig? Engines = null)
{
    /// <summary>The largest number of days a chat history may be kept before it is deleted.</summary>
    public const int MaxHistoryDays = 3650;

    /// <summary>The MCP server definitions, or an empty map when the file has none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, FleetMcpServerConfig> McpServerMap =>
        McpServers ?? new Dictionary<string, FleetMcpServerConfig>(StringComparer.Ordinal);

    /// <summary>Without a chatApprovals block, command and HTTP tools ask before running.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FleetChatApprovalConfig ChatApprovalSettings => (ChatApprovals ?? new FleetChatApprovalConfig(Mode: "risky")).Resolved();

    /// <summary>What applies when the file has no weeklyProbe block: the weekly measurement is off.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FleetWeeklyProbeConfig WeeklyProbeSettings => WeeklyProbe ?? new FleetWeeklyProbeConfig();

    /// <summary>What applies when the file has no engines block: engines a switch leaves unused are turned off.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public FleetEnginesConfig EngineSettings => Engines ?? new FleetEnginesConfig();

    /// <summary>Tools made from commands in the Config panel (see CustomTools.cs).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<string, FleetCustomToolConfig> CustomToolMap =>
        CustomTools ?? new Dictionary<string, FleetCustomToolConfig>(StringComparer.Ordinal);

    /// <summary>The hosts on a private network that the web fetch tool may reach, from its settings.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> WebFetchAllowedInternalHosts =>
        Tools.TryGetValue("webFetch", out FleetToolConfig? webFetch) && webFetch is not null
            ? webFetch.AllowedInternalHosts ?? []
            : [];

    /// <summary>The public hosts the web fetch tool may reach, from its settings.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<string> WebFetchAllowedHosts =>
        Tools.TryGetValue("webFetch", out FleetToolConfig? webFetch) && webFetch is not null
            ? webFetch.AllowedHosts ?? []
            : [];

    /// <summary>Whether the named tool is on. A tool missing from the file counts as on.</summary>
    /// <param name="name">The tool's name as the config lists it.</param>
    public bool IsToolEnabled(string name) =>
        !Tools.TryGetValue(name, out FleetToolConfig? tool) || tool.Enabled;
}

/// <summary>Plan settings from the config file.</summary>
/// <param name="TestWriterNode">
/// Who writes the tests step of a tests-first plan: "auto", "step" or the name of a configured non-vision node (see
/// TestWriterChoice). Null or missing means <see cref="DefaultTestWriter"/>.
/// </param>
/// <param name="HeavyStepsOnHub">
/// Whether the hub's model writes the heavy steps in Conservative mode, while their files and checks stay on a worker. Off by
/// default: then the model of the worker that holds the files writes them (see PlanRunnerServices.HubWrites).
/// </param>
internal sealed record FleetPlanConfig(string? TestWriterNode = null, bool HeavyStepsOnHub = false)
{
    /// <summary>
    /// The test writer used when plan.testWriterNode is not set. This is the one place to change that default: "auto" (the hub when
    /// hub use is allowed, else another heavy-tier node, else the step's own model), "step" (always the step's own model) or the
    /// name of a node. A node named here that the fleet does not have falls back to "auto" at run time.
    /// </summary>
    public const string DefaultTestWriter = TestWriterChoice.AutoWord;
}

/// <summary>
/// The thresholds the model-fit probe uses to decide which model sizes run well on a machine.
/// </summary>
/// <param name="MinSpeedFraction">The lowest speed, as a fraction of the baseline speed, that still counts as usable.</param>
/// <param name="FullFitShare">The share of the model that must sit in graphics memory for a size to count as fully fitting.</param>
/// <param name="ConstrainedSpeedFraction">The stricter speed fraction applied to the smallest size.</param>
internal sealed record FleetLabConfig(double MinSpeedFraction = 0.70, double FullFitShare = 0.90, double ConstrainedSpeedFraction = 0.80);
