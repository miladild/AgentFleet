namespace AgentFleet;

/// <summary>What the command tool is built from: the shell options and the logger its commands write to.</summary>
internal sealed record ShellToolSettings(HubShellOptions Options, Microsoft.Extensions.Logging.ILogger Logger);
