using System.Net.Sockets;
using System.Text;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>
/// The sandbox executor's SSH path: runs the container on a remote Docker host over an SSH connection.
/// </summary>
internal sealed partial class DockerSandboxExecutor
{
    private async Task<SandboxExecutionResult> ExecuteOverSshAsync(
        List<string> dockerArguments,
        string containerName,
        string code,
        CancellationToken cancellationToken)
    {
        string? seenHostKey = null;
        using SshClient sshClient = SandboxSsh.CreateClient(_options, fingerprint => seenHostKey = fingerprint);

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_options.ExecutionTimeout);

        try
        {
            return await RunSshCommandAsync(sshClient, dockerArguments, code, timeoutSource.Token, cancellationToken);
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            LogTimeout(containerName);
            await KillRemoteContainerAsync(containerName, cancellationToken);
            return TimeoutResult();
        }
        catch (SshConnectionException) when (_options.HostKey is not null && seenHostKey is not null && seenHostKey != _options.HostKey)
        {
            _logger.LogError("Sandbox machine {Host} answered with host key {Seen}, not the remembered {Expected}; refused.",
                _options.Host, seenHostKey, _options.HostKey);
            return new SandboxExecutionResult(false, string.Empty, null, false, SshHostKey.HostKeyChanged);
        }
        catch (Exception exception) when (exception is SshException or SocketException)
        {
            _logger.LogError(exception, "Sandbox execution {Container} failed to reach {Host}.", containerName, _options.Host);
            await KillRemoteContainerAsync(containerName, cancellationToken);
            return new SandboxExecutionResult(false, string.Empty, null, false,
                $"Sandbox execution failed: {exception.Message}");
        }
        finally
        {
            DisconnectIfConnected(sshClient);
        }
    }

    private async Task<SandboxExecutionResult> RunSshCommandAsync(
        SshClient sshClient,
        List<string> dockerArguments,
        string code,
        CancellationToken timeoutToken,
        CancellationToken cancellationToken)
    {
        string dockerCommand = (_options.UseSudo ? "sudo docker " : "docker ") + string.Join(' ', dockerArguments);
        await Task.Run(sshClient.Connect, cancellationToken);

        using SshCommand command = sshClient.CreateCommand(dockerCommand);
        command.CommandTimeout = _options.ExecutionTimeout;
        await ExecuteWithInputAsync(command, code, timeoutToken, cancellationToken);

        return FinishedResult(command.ExitStatus ?? -1, command.Result, command.Error);
    }

    private static void DisconnectIfConnected(SshClient sshClient)
    {
        if (sshClient.IsConnected)
        {
            sshClient.Disconnect();
        }
    }

    /// <summary>Starts the command, writes the code to its input and waits for it to finish.</summary>
    private static async Task ExecuteWithInputAsync(SshCommand command, string code, CancellationToken timeoutToken, CancellationToken cancellationToken)
    {
        Task executeTask = command.ExecuteAsync(timeoutToken);

        using (Stream inputStream = command.CreateInputStream())
        {
            byte[] codeBytes = Encoding.UTF8.GetBytes(code);
            await inputStream.WriteAsync(codeBytes, cancellationToken);
        }

        await executeTask;
    }


    // Best-effort: the sandbox timeout above only stops us waiting, not the container itself,
    // since it runs on a separate machine over a channel we may have just abandoned. This is
    // a second, independent SSH connection specifically to make sure a runaway container
    // does not keep consuming that machine's resources.
    private async Task KillRemoteContainerAsync(string containerName, CancellationToken cancellationToken)
    {
        try
        {
            using SshClient killClient = SandboxSsh.CreateClient(_options);
            await Task.Run(killClient.Connect, cancellationToken);
            string sudo = _options.UseSudo ? "sudo " : string.Empty;
            using SshCommand killCommand = killClient.CreateCommand($"{sudo}docker kill {containerName}");
            killCommand.CommandTimeout = TimeSpan.FromSeconds(10);
            await killCommand.ExecuteAsync(CancellationToken.None);
            killClient.Disconnect();
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception,
                "Failed to force-kill sandbox container {Container}; it may still be running on {Host}.",
                containerName, _options.Host);
        }
    }
}
