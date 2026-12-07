using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>Checks an SSH machine's host key against the one remembered for it, so a connection to someone else at that address is refused.</summary>
internal static class SshHostKey
{
    /// <summary>"SHA256:..." the way ssh-keygen -l prints it.</summary>
    public static string Fingerprint(HostKeyEventArgs e) => $"SHA256:{e.FingerPrintSHA256}";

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

    /// <summary>
    /// The message shown when the sandbox machine's host key is not the remembered one, with the steps to remember a reinstalled machine's new key.
    /// </summary>
    public const string HostKeyChanged =
        "The sandbox machine's identity (its SSH host key) is not the one the fleet remembered, so it refused to connect. " +
        "If that machine was reinstalled, open Config, Sandbox, press Test and then Save to remember its new key. If not, something else is answering at that address.";
}
