using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>
/// The SSH and SFTP connections to one worker: connecting pinned to its host key, checking the account is not an administrator,
/// and running commands there with a timeout that keeps what a killed command printed.
/// </summary>
internal sealed class WorkerConnection(string machine, FleetWorkerWorkspaceConfig config, TimeSpan commandTimeout) : IDisposable
{
    // SSH.NET reads a command's output streams, which can stay open after a timeout; a read that waits on them must not hold up the failure.
    private static readonly TimeSpan PartialOutputReadLimit = TimeSpan.FromSeconds(5);

    // How long removing a step command's temp folder may take.
    private static readonly TimeSpan TempFolderRemoveLimit = TimeSpan.FromSeconds(30);

    /// <summary>Whether the worker's file system ignores the case of names: a Windows worker does, a Linux one does not.</summary>
    public bool NamesIgnoreCase => WorkerPathRules.IsWindowsPlatform(config.Platform);

    /// <summary>The SFTP client; null until connected.</summary>
    public SftpClient? Sftp { get; private set; }

    /// <summary>The SSH client; null until connected.</summary>
    public SshClient? Ssh { get; private set; }

    /// <summary>
    /// Opens the SFTP and SSH connections to the worker, pinned to its configured host key, and checks that the account is not an administrator.
    /// </summary>
    public void Connect()
    {
        if (string.IsNullOrWhiteSpace(config.HostKey) || !config.HostKey.StartsWith("SHA256:", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Worker workspace unavailable: {machine} must have a pinned SHA256 SSH host key.");
        }

        string keyPath = Environment.ExpandEnvironmentVariables(config.KeyPath.Trim());
        if (!Path.IsPathRooted(keyPath)) keyPath = Path.GetFullPath(keyPath);
        if (!File.Exists(keyPath)) throw new FileNotFoundException($"The SSH key configured for worker '{machine}' was not found.", keyPath);

        // When no address answers, the name is kept, so the sign-in fails with its own reason.
        string host = MachineConnector.Shared.FirstAnsweringAddressAsync(config.Host.Trim(), config.Port, CancellationToken.None)
            .GetAwaiter().GetResult()?.ToString() ?? config.Host;
        Sftp = new SftpClient(host, config.Port, config.User, new PrivateKeyFile(keyPath));
        Ssh = new SshClient(host, config.Port, config.User, new PrivateKeyFile(keyPath));
        Sftp.OperationTimeout = TimeSpan.FromMinutes(2);
        Sftp.KeepAliveInterval = TimeSpan.FromSeconds(30);
        Ssh.KeepAliveInterval = TimeSpan.FromSeconds(30);
        Sftp.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
        Ssh.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
        SshHostKey.Guard(Sftp, config.HostKey, null);
        SshHostKey.Guard(Ssh, config.HostKey, null);
        Sftp.Connect();
        Ssh.Connect();
        ValidateWorkerAccount();
    }

    /// <summary>
    /// Closes both connections and connects again, with the same checks as the first connect.
    /// </summary>
    public Task ReconnectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { Sftp?.Dispose(); } catch { }
        try { Ssh?.Dispose(); } catch { }
        Sftp = null;
        Ssh = null;
        Connect();
        return Task.CompletedTask;
    }

    private void ValidateWorkerAccount()
    {
        string probe = config.Platform == "linux"
            ? "id -u; id -nG; if command -v sudo >/dev/null 2>&1 && sudo -n true >/dev/null 2>&1; then echo __FLEET_SUDO__; fi"
            : "whoami /groups /fo csv";
        using SshCommand command = Ssh!.CreateCommand(probe);
        command.CommandTimeout = TimeSpan.FromSeconds(15);
        string result = command.Execute();
        if (command.ExitStatus != 0)
            throw new InvalidOperationException($"Worker workspace unavailable: could not verify that {machine}'s SSH account is non-admin.");

        if (config.Platform == "linux")
        {
            string[] lines = result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool root = lines.FirstOrDefault() == "0";
            string groups = lines.Skip(1).FirstOrDefault() ?? string.Empty;
            bool elevatedGroup = groups.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(group =>
                group is "sudo" or "wheel" or "docker" or "lxd" or "disk");
            if (root || elevatedGroup || result.Contains("__FLEET_SUDO__", StringComparison.Ordinal))
                throw new InvalidOperationException($"Worker workspace unavailable: SSH account '{config.User}' on {machine} has administrator/root or passwordless sudo access. Use the dedicated limited account from the setup instructions.");
        }
        else if (result.Contains("S-1-5-32-544", StringComparison.OrdinalIgnoreCase) ||
                 result.Contains("BUILTIN\\Administrators", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Worker workspace unavailable: SSH account '{config.User}' on {machine} belongs to the Windows Administrators group. Use a dedicated standard account.");
        }
    }

    /// <summary>
    /// Tells whether the worker answers a short command within ten seconds. Any failure counts as no answer.
    /// </summary>
    public async Task<bool> AnswersAsync(CancellationToken cancellationToken)
    {
        try
        {
            using SshCommand command = Ssh!.CreateCommand("echo fleet-alive");
            command.CommandTimeout = TimeSpan.FromSeconds(10);
            await command.ExecuteAsync(cancellationToken);
            return command.Result.Contains("fleet-alive", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>
    /// Runs a command on the worker with the configured timeout and returns its exit status and its output text.
    /// </summary>
    public async Task<(int? ExitStatus, string Output)> RunAsync(string remoteCommand, CancellationToken cancellationToken)
    {
        using SshCommand remote = Ssh!.CreateCommand(remoteCommand);
        remote.CommandTimeout = commandTimeout;
        await ExecuteWithPartialOutputAsync(remote, cancellationToken);
        return (remote.ExitStatus, WorkerShellCommands.CommandOutputText(remote));
    }

    /// <summary>
    /// Runs a step's command (see <see cref="RunAsync"/>) with TEMP, TMP and TMPDIR pointed at a fresh folder of its own beside the
    /// plan folder, and removes that folder afterwards, so a test that deletes its temp folder cannot delete the account's.
    /// </summary>
    public async Task<(int? ExitStatus, string Output)> RunStepCommandAsync(string remoteRoot, string command, CancellationToken cancellationToken)
    {
        string tempFolder = WorkerPathRules.JoinRemote(WorkerShellCommands.TempRootPath(remoteRoot), Guid.NewGuid().ToString("N"));
        try
        {
            return await RunAsync(WorkerShellCommands.WithTempFolder(config.Platform, tempFolder, command), cancellationToken);
        }
        finally
        {
            await RemoveTempFolderAsync(tempFolder);
        }
    }

    // Best effort and short: a broken connection or a file a left-running process holds must not hold up or fail the command's result.
    private async Task RemoveTempFolderAsync(string tempFolder)
    {
        try
        {
            using SshCommand remove = Ssh!.CreateCommand(WorkerShellCommands.BuildScratchDeleteCommand(config.Platform, tempFolder));
            remove.CommandTimeout = TempFolderRemoveLimit;
            await remove.ExecuteAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // The folder sits outside the project; a leftover costs disk only.
        }
    }

    /// <summary>
    /// Runs a command and returns only what it printed on stdout; a timeout reports the output so far.
    /// </summary>
    public async Task<string> RunForResultAsync(string remoteCommand, CancellationToken cancellationToken)
    {
        using var command = Ssh!.CreateCommand(remoteCommand);
        command.CommandTimeout = commandTimeout;
        await ExecuteWithPartialOutputAsync(command, cancellationToken);
        return command.Result;
    }

    /// <summary>
    /// Runs a command that must succeed; a non-zero exit is reported as an IOException with the given message.
    /// </summary>
    public async Task RunRawAsync(string commandText, string failureMessage, CancellationToken cancellationToken)
    {
        using SshCommand command = Ssh!.CreateCommand(commandText);
        command.CommandTimeout = commandTimeout;
        await command.ExecuteAsync(cancellationToken);
        if (command.ExitStatus != 0) throw new IOException(failureMessage);
    }

    // What a command printed before its timeout, or null when none can be read in time or it printed nothing.
    private static async Task<string?> PartialOutputOfAsync(SshCommand command)
    {
        try
        {
            return await Task.Run(() => WorkerShellCommands.PartialOutputText(command.Result, command.Error)).WaitAsync(PartialOutputReadLimit);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // A command that outlives its timeout reports the output it printed so far, so the failure says where it got stuck.
    private static async Task ExecuteWithPartialOutputAsync(SshCommand command, CancellationToken cancellationToken)
    {
        try { await command.ExecuteAsync(cancellationToken); }
        catch (SshOperationTimeoutException exception)
        {
            throw new WorkerCommandTimeoutException(exception.Message, exception, await PartialOutputOfAsync(command));
        }
    }

    /// <summary>Closes both connections.</summary>
    public void Dispose()
    {
        Sftp?.Dispose();
        Ssh?.Dispose();
    }
}
