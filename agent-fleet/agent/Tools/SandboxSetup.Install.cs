using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>
/// Installs the fleet's public key on a sandbox host using the password once, so later connections need no
/// password.
/// </summary>
internal static partial class SandboxSetup
{
    /// <summary>
    /// Signs in with the machine's password once and adds the fleet's public key to that account's
    /// authorized_keys, then checks the key works. The password is used for this one connection and is
    /// never stored or logged.
    /// </summary>
    public static async Task<KeyInstallResult> InstallKeyAsync(
        SshPasswordLogin login, string keyPath, string? expectedHostKey, CancellationToken cancellationToken)
    {
        SshKeyInfo key = ReadKey(keyPath);
        if (key.PublicKey is null)
        {
            return new KeyInstallResult(false, key.Problem ?? $"There is no key at {key.Path} yet. Create one first.", null);
        }

        return await InstallPublicKeyOverPasswordAsync(login, key.PublicKey, expectedHostKey, cancellationToken);
    }

    // One password connection that adds the key and is closed again; every failure is reported as a result, not thrown.
    private static async Task<KeyInstallResult> InstallPublicKeyOverPasswordAsync(
        SshPasswordLogin login, string publicKey, string? expectedHostKey, CancellationToken cancellationToken)
    {
        string? seen = null;
        using var client = new SshClient(PasswordConnection(login.Host, login.Port, login.User, login.Password));
        SshHostKey.Guard(client, expectedHostKey, fingerprint => seen = fingerprint);
        try
        {
            await client.ConnectAsync(cancellationToken);
            KeyInstallResult? refusal = await AddKeyAsync(client, publicKey, seen, cancellationToken);
            if (refusal is not null)
            {
                return refusal;
            }
        }
        catch (SshConnectionException) when (expectedHostKey is not null && seen is not null && seen != expectedHostKey)
        {
            return new KeyInstallResult(false, SshHostKey.HostKeyChanged, seen);
        }
        catch (SshAuthenticationException)
        {
            return new KeyInstallResult(false, $"{login.Host} did not accept that password for {login.User}. Some machines only allow keys; then add the public key by hand.", seen);
        }
        catch (Exception exception) when (exception is SshException or System.Net.Sockets.SocketException or TimeoutException)
        {
            return new KeyInstallResult(false, ConnectProblem(login.Host, login.Port, exception), seen);
        }
        finally
        {
            if (client.IsConnected)
            {
                client.Disconnect();
            }
        }

        return new KeyInstallResult(true, $"The fleet's key is now on {login.Host} for {login.User}. Press Test to check Docker there.", seen);
    }

    private static Renci.SshNet.ConnectionInfo PasswordConnection(string host, int port, string user, string password)
    {
        var keyboard = new KeyboardInteractiveAuthenticationMethod(user);
        keyboard.AuthenticationPrompt += (_, e) =>
        {
            foreach (AuthenticationPrompt prompt in e.Prompts)
            {
                prompt.Response = password;
            }
        };

        return new Renci.SshNet.ConnectionInfo(host, port, user, new PasswordAuthenticationMethod(user, password), keyboard)
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    /// <summary>Adds the public key on a connected machine. Null when the key is in place; otherwise the reason it is not.</summary>
    private static async Task<KeyInstallResult?> AddKeyAsync(SshClient client, string publicKey, string? seen, CancellationToken cancellationToken)
    {
        using SshCommand uname = client.CreateCommand("uname -s");
        uname.CommandTimeout = TimeSpan.FromSeconds(15);
        await uname.ExecuteAsync(cancellationToken);
        if (uname.ExitStatus != 0 || uname.Result.Trim() is not ("Linux" or "Darwin" or "FreeBSD"))
        {
            return new KeyInstallResult(false,
                "That machine does not look like Linux or macOS, so the fleet will not change its settings. " +
                "On Windows, add the public key below to C:\\ProgramData\\ssh\\administrators_authorized_keys (administrators) or %USERPROFILE%\\.ssh\\authorized_keys by hand.", seen);
        }

        using SshCommand install = client.CreateCommand(AuthorizedKeysScript(publicKey));
        install.CommandTimeout = TimeSpan.FromSeconds(15);
        await install.ExecuteAsync(cancellationToken);
        if (install.ExitStatus != 0)
        {
            return new KeyInstallResult(false, $"Adding the key failed: {FirstLine(install.Error)}", seen);
        }

        return null;
    }

    // The key is checked against a strict pattern before this runs, so it holds no quote or shell character.
    private static string AuthorizedKeysScript(string line) =>
        "umask 077; mkdir -p ~/.ssh && touch ~/.ssh/authorized_keys && " +
        $"(grep -qxF '{line}' ~/.ssh/authorized_keys || printf '%s\\n' '{line}' >> ~/.ssh/authorized_keys) && " +
        "chmod 700 ~/.ssh && chmod 600 ~/.ssh/authorized_keys";
}
