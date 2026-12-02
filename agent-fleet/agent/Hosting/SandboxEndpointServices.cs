namespace AgentFleet;

/// <summary>What the code sandbox endpoints read and change: the saved config, the sandbox itself, its log and the host configuration.</summary>
internal sealed record SandboxEndpointServices(
    FleetConfigStore ConfigStore,
    SandboxHolder Sandbox,
    Microsoft.Extensions.Logging.ILogger SandboxLogger,
    IConfiguration Configuration);
