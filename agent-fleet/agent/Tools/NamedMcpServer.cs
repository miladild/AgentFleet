namespace AgentFleet;

/// <summary>An MCP server from the configuration, with the name it is listed under in the fleet.</summary>
internal sealed record NamedMcpServer(string Name, FleetMcpServerConfig Server);
