using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>SSH connections to the sandbox machine, with its identity checked when one has been remembered.</summary>
internal static class SandboxSsh
{
    /// <summary>"SHA256:..." the way ssh-keygen -l prints it.</summary>
    public static string Fingerprint(HostKeyEventArgs e) => $"SHA256:{e.FingerPrintSHA256}";

    public static SshClient CreateClient(DockerSandboxOptions options, Action<string>? seen = null)
    {
        var client = new SshClient(options.Host, options.Port, options.User, new PrivateKeyFile(options.KeyPath));
        client.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
        Guard(client, options.HostKey, seen);
        return client;
    }

    /// <summary>
    /// Refuses a machine whose host key differs from the remembered one (someone else answering at that
    /// address). With nothing remembered yet, any key is accepted, as before, and reported to <paramref name="seen"/>.
    /// </summary>
    public static void Guard(BaseClient client, string? expected, Action<string>? seen)
    {
        client.HostKeyReceived += (_, e) =>
        {
            string fingerprint = Fingerprint(e);
            seen?.Invoke(fingerprint);
            e.CanTrust = string.IsNullOrWhiteSpace(expected) || string.Equals(fingerprint, expected.Trim(), StringComparison.Ordinal);
        };
    }

    public const string HostKeyChanged =
        "The sandbox machine's identity (its SSH host key) is not the one the fleet remembered, so it refused to connect. " +
        "If that machine was reinstalled, open Config, Sandbox, press Test and then Save to remember its new key. If not, something else is answering at that address.";
}
