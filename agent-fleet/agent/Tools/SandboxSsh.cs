using Renci.SshNet;

namespace AgentFleet;

/// <summary>SSH connections to the sandbox machine, with its identity checked when one has been remembered.</summary>
internal static class SandboxSsh
{
    /// <summary>
    /// Opens an SSH client to the sandbox machine and refuses the connection unless its host key matches the one remembered, when there is one.
    /// </summary>
    public static SshClient CreateClient(DockerSandboxOptions options, Action<string>? seen = null)
    {
        var client = new SshClient(options.Host, options.Port, options.User, new PrivateKeyFile(options.KeyPath));
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
        SshHostKey.Guard(client, options.HostKey, seen);
        return client;
    }
}
