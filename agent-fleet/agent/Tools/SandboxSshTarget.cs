namespace AgentFleet;

/// <summary>The ssh machine a Docker sandbox runs on: where it is, who signs in, with which key, and whether Docker needs sudo.</summary>
internal sealed record SandboxSshTarget(string Host, int Port, string User, string KeyPath, bool UseSudo, string? HostKey)
{
    /// <summary>What a sandbox that does not use ssh carries in place of a target.</summary>
    public static SandboxSshTarget NotUsed { get; } = new(string.Empty, 0, string.Empty, string.Empty, false, null);
}
