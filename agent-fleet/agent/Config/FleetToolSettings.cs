namespace AgentFleet;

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
internal sealed record FleetMcpServerConfig(
    string Type,
    string? Command = null,
    IReadOnlyList<string>? Args = null,
    IReadOnlyDictionary<string, string>? Env = null,
    string? Url = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    bool Enabled = true);
