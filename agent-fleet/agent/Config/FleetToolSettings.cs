namespace AgentFleet;

/// <summary>One built-in tool's entry in the config: whether it is on, and for web fetch, the hosts it may reach.</summary>
/// <param name="Enabled">True when the tool is offered to the model.</param>
/// <param name="AllowedInternalHosts">webFetch only: the private-network hosts the tool may reach. Missing means none.</param>
/// <param name="AllowedHosts">webFetch only: the public hosts the tool may reach. Missing means none.</param>
internal sealed record FleetToolConfig(
    bool Enabled,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? AllowedInternalHosts = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<string>? AllowedHosts = null);

/// <summary>
/// One MCP server whose tools join the fleet's built-in ones. Field names match VS
/// Code's mcp.json so an entry can be pasted across. Values in Args, Env, Url and
/// Headers may reference machine environment variables as ${env:NAME}, so secrets
/// never have to be written into this file.
/// </summary>
/// <param name="Type">"stdio" (a local process) or "http" (a remote server).</param>
/// <param name="Command">stdio only: the program that is started.</param>
/// <param name="Args">stdio only: the arguments given to the program.</param>
/// <param name="Env">stdio only: environment variables set for the program.</param>
/// <param name="Url">http only: the address of the server.</param>
/// <param name="Headers">http only: headers sent with each request to the server.</param>
/// <param name="Enabled">False keeps the server in the file but does not connect to it.</param>
internal sealed record FleetMcpServerConfig(
    string Type,
    string? Command = null,
    IReadOnlyList<string>? Args = null,
    IReadOnlyDictionary<string, string>? Env = null,
    string? Url = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    bool Enabled = true);
