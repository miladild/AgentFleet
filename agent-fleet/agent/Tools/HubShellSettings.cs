namespace AgentFleet;

/// <summary>How the hub's shell runs a command: its limits and the logger that records what happened.</summary>
internal sealed record HubShellSettings(HubShellOptions Options, ILogger Logger);
