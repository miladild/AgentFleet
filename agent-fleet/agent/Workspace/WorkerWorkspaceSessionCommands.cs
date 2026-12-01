using System.Diagnostics;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

// Connecting to the worker, checking the account, and running commands and scratch checks there.
internal sealed partial class WorkerWorkspaceSession
{
    internal void Connect()
    {
        if (string.IsNullOrWhiteSpace(_config.HostKey) || !_config.HostKey.StartsWith("SHA256:", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Worker workspace unavailable: {Machine} must have a pinned SHA256 SSH host key.");
        }

        string keyPath = Environment.ExpandEnvironmentVariables(_config.KeyPath.Trim());
        if (!Path.IsPathRooted(keyPath)) keyPath = Path.GetFullPath(keyPath);
        if (!File.Exists(keyPath)) throw new FileNotFoundException($"The SSH key configured for worker '{Machine}' was not found.", keyPath);

        _sftp = new SftpClient(_config.Host, _config.Port, _config.User, new PrivateKeyFile(keyPath));
        _ssh = new SshClient(_config.Host, _config.Port, _config.User, new PrivateKeyFile(keyPath));
        _sftp.OperationTimeout = TimeSpan.FromMinutes(2);
        _sftp.KeepAliveInterval = TimeSpan.FromSeconds(30);
        _ssh.KeepAliveInterval = TimeSpan.FromSeconds(30);
        _sftp.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
        _ssh.ConnectionInfo.Timeout = TimeSpan.FromSeconds(15);
        SandboxSsh.Guard(_sftp, _config.HostKey, null);
        SandboxSsh.Guard(_ssh, _config.HostKey, null);
        _sftp.Connect();
        _ssh.Connect();
        ValidateWorkerAccount();
    }

    public Task ReconnectAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try { _sftp?.Dispose(); } catch { }
        try { _ssh?.Dispose(); } catch { }
        _sftp = null;
        _ssh = null;
        Connect();
        return Task.CompletedTask;
    }

    private void ValidateWorkerAccount()
    {
        string probe = _config.Platform == "linux"
            ? "id -u; id -nG; if command -v sudo >/dev/null 2>&1 && sudo -n true >/dev/null 2>&1; then echo __FLEET_SUDO__; fi"
            : "whoami /groups /fo csv";
        using SshCommand command = _ssh!.CreateCommand(probe);
        command.CommandTimeout = TimeSpan.FromSeconds(15);
        string result = command.Execute();
        if (command.ExitStatus != 0)
            throw new InvalidOperationException($"Worker workspace unavailable: could not verify that {Machine}'s SSH account is non-admin.");

        if (_config.Platform == "linux")
        {
            string[] lines = result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool root = lines.FirstOrDefault() == "0";
            string groups = lines.Skip(1).FirstOrDefault() ?? string.Empty;
            bool elevatedGroup = groups.Split(' ', StringSplitOptions.RemoveEmptyEntries).Any(group =>
                group is "sudo" or "wheel" or "docker" or "lxd" or "disk");
            if (root || elevatedGroup || result.Contains("__FLEET_SUDO__", StringComparison.Ordinal))
                throw new InvalidOperationException($"Worker workspace unavailable: SSH account '{_config.User}' on {Machine} has administrator/root or passwordless sudo access. Use the dedicated limited account from the setup instructions.");
        }
        else if (result.Contains("S-1-5-32-544", StringComparison.OrdinalIgnoreCase) ||
                 result.Contains("BUILTIN\\Administrators", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Worker workspace unavailable: SSH account '{_config.User}' on {Machine} belongs to the Windows Administrators group. Use a dedicated standard account.");
        }
    }

    private static bool IsWindowsPlatform(string platform) => string.Equals(platform, "windows", StringComparison.OrdinalIgnoreCase);

    public IDisposable Enter() => WorkerWorkspaceContext.Push(this);

    // The newest part of what a killed command printed is kept: a failing assertion is printed last, before the process hangs.
    private const int MaxPartialOutputCharacters = 20_000;

    internal static string? PartialOutputText(string? stdout, string? stderr)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(stdout)) text.Append(stdout);
        if (!string.IsNullOrWhiteSpace(stderr))
        {
            if (text.Length > 0) text.Append('\n');
            text.Append("--- stderr ---\n").Append(stderr);
        }

        if (text.Length == 0) return null;
        string kept = text.Length <= MaxPartialOutputCharacters
            ? text.ToString()
            : text.ToString(text.Length - MaxPartialOutputCharacters, MaxPartialOutputCharacters);
        return char.IsLowSurrogate(kept[0]) ? kept[1..] : kept;
    }

    // What a command printed before its timeout, or null when none can be read in time or it printed nothing.
    private static async Task<string?> PartialOutputOfAsync(SshCommand command)
    {
        try
        {
            return await Task.Run(() => PartialOutputText(command.Result, command.Error)).WaitAsync(PartialOutputReadLimit);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public async Task<bool> AnswersAsync(CancellationToken cancellationToken)
    {
        try
        {
            using SshCommand command = _ssh!.CreateCommand("echo fleet-alive");
            command.CommandTimeout = TimeSpan.FromSeconds(10);
            await command.ExecuteAsync(cancellationToken);
            return command.Result.Contains("fleet-alive", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    public async Task<string> RunCommandAsync(string command, string? workingDirectory, CancellationToken cancellationToken, string auditTool = "run_command")
    {
        string directory = ResolveRemotePath(workingDirectory);
        Audit(auditTool);
        string remoteCommand = _config.Platform == "windows"
            ? BuildWindowsCommand(directory, command)
            : $"cd {QuotePosix(directory)} && {command}";
        using SshCommand remote = _ssh!.CreateCommand(remoteCommand);
        remote.CommandTimeout = _commandTimeout;
        await ExecuteWithPartialOutputAsync(remote, cancellationToken);
        return CommandOutputText(remote);
    }

    internal async Task<FailFirstCheckResult> RunScratchCheckAsync(
        IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken)
    {
        if (PlanRunnerToolPolicy.CommandRefusal(command) is { } refusal)
            throw new WorkerPathRefusedException(refusal);
        string scratch = ScratchPath(RemoteRoot);
        try
        {
            await RunRemoteRawAsync(BuildScratchCopyCommand(_config.Platform, RemoteRoot, scratch), cancellationToken);
            await WriteScratchOverlayAsync(scratch, overlay, cancellationToken);
            return await RunCommandInScratchAsync(scratch, command, cancellationToken);
        }
        finally
        {
            try { await RunRemoteRawAsync(BuildScratchDeleteCommand(_config.Platform, scratch), CancellationToken.None); }
            catch { }
        }
    }

    // A file with no bytes is removed from the scratch copy, so the check sees the step's own view of the project.
    private async Task WriteScratchOverlayAsync(string scratch, IReadOnlyDictionary<string, byte[]?> overlay, CancellationToken cancellationToken)
    {
        foreach ((string relative, byte[]? bytes) in overlay)
        {
            string path = JoinRemote(scratch, LocalRelativePath(relative));
            if (bytes is null)
            {
                if (_sftp!.Exists(path)) _sftp.DeleteFile(path);
                continue;
            }
            CreateDirectoryTree(Parent(path));
            using var output = _sftp!.Open(path, FileMode.Create, FileAccess.Write);
            await output.WriteAsync(bytes, cancellationToken);
        }
    }

    private async Task<FailFirstCheckResult> RunCommandInScratchAsync(string scratch, string command, CancellationToken cancellationToken)
    {
        string remote = _config.Platform == "windows" ? BuildWindowsCommand(scratch, command) : $"cd {QuotePosix(scratch)} && {command}";
        var timer = Stopwatch.StartNew();
        using SshCommand check = _ssh!.CreateCommand(remote);
        check.CommandTimeout = _commandTimeout;
        await ExecuteWithPartialOutputAsync(check, cancellationToken);
        timer.Stop();
        // The end of a long output is kept: that is where a failing check prints its result.
        string outputText = CommandOutputText(check);
        return new FailFirstCheckResult(check.ExitStatus ?? -1, outputText.Length <= 20_000 ? outputText : outputText[^20_000..], timer.Elapsed.TotalSeconds);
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

    private static string CommandOutputText(SshCommand command)
    {
        string output = $"Exit code: {command.ExitStatus}\n--- stdout ---\n{command.Result}";
        if (!string.IsNullOrWhiteSpace(command.Error)) output += $"\n--- stderr ---\n{command.Error}";
        return output;
    }

    // The scratch folder is a sibling of the plan folder, never inside it or equal to it, so a delete can only name the scratch folder.
    internal static string ScratchPath(string remoteRoot)
    {
        string root = remoteRoot.TrimEnd('/', '\\');
        if (root.Length == 0) throw new ArgumentException("The worker plan folder has no path.", nameof(remoteRoot));
        return root + "-scratch";
    }

    internal static string BuildScratchCopyCommand(string platform, string remoteRoot, string scratch)
    {
        if (platform != "windows")
            return $"rm -rf -- {QuotePosix(scratch)} && cp -a -- {QuotePosix(remoteRoot)} {QuotePosix(scratch)}";
        string source = PowerShellLiteral(WindowsPath(remoteRoot));
        string target = PowerShellLiteral(WindowsPath(scratch));
        return $"if (Test-Path -LiteralPath {target}) {{ Remove-Item -LiteralPath {target} -Recurse -Force }}; " +
            $"New-Item -ItemType Directory -Path {target} | Out-Null; robocopy {source} {target} /E /COPY:DAT /R:1 /W:1; " +
            "if ($LASTEXITCODE -gt 7) { exit $LASTEXITCODE }; exit 0";
    }

    internal static string BuildScratchDeleteCommand(string platform, string scratch) =>
        platform == "windows"
            ? $"Remove-Item -LiteralPath {PowerShellLiteral(WindowsPath(scratch))} -Recurse -Force -ErrorAction SilentlyContinue"
            : $"rm -rf -- {QuotePosix(scratch)}";

    private static string PowerShellLiteral(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";

    private async Task RunRemoteRawAsync(string commandText, CancellationToken cancellationToken)
    {
        using SshCommand command = _ssh!.CreateCommand(commandText);
        command.CommandTimeout = _commandTimeout;
        await command.ExecuteAsync(cancellationToken);
        if (command.ExitStatus != 0) throw new IOException("Could not prepare the worker scratch copy.");
    }

    public Task<string> RunGitCommandAsync(string repositoryPath, string arguments, CancellationToken cancellationToken) =>
        RunCommandAsync("git " + arguments, repositoryPath, cancellationToken, "run_git_command");

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sftp?.Dispose();
        _ssh?.Dispose();
        _gate.Dispose();
    }
}
