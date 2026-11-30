using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

internal static partial class SandboxSetup
{
    /// <summary>
    /// Downloads the sandbox images in the background and then runs a real snippet, so the first call a
    /// model makes does not spend its whole timeout waiting for a download.
    /// </summary>
    public static bool StartPrepare(DockerSandboxOptions options, ILogger logger)
    {
        lock (PrepareGate)
        {
            if (_prepare?.State == ModelPullService.Running)
            {
                return false;
            }

            _prepare = new SandboxPrepareStatus(ModelPullService.Running, "starting", null, null, DateTimeOffset.UtcNow);
        }

        _ = Task.Run(async () =>
        {
            DateTimeOffset started = _prepare!.StartedAtUtc;
            void Report(string step) => _prepare = new SandboxPrepareStatus(ModelPullService.Running, step, null, null, started);
            try
            {
                foreach (string image in Images)
                {
                    Report($"downloading {image}");
                    string? problem = await PullAsync(options, image);
                    if (problem is not null)
                    {
                        _prepare = new SandboxPrepareStatus(ModelPullService.Failed, $"downloading {image}", null, problem, started);
                        return;
                    }
                }

                Report("running a test snippet");
                var executor = new DockerSandboxExecutor(options, logger);
                SandboxExecutionResult result = await executor.ExecuteAsync("python", "print('hello from the sandbox')", CancellationToken.None);
                _prepare = result.Succeeded && result.Output.Contains("hello from the sandbox", StringComparison.Ordinal)
                    ? new SandboxPrepareStatus(ModelPullService.Done, "done", result.Output.Trim(), null, started)
                    : new SandboxPrepareStatus(ModelPullService.Failed, "running a test snippet", result.Output, result.Error ?? $"Exit code {result.ExitCode}.", started);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Preparing the sandbox failed.");
                string problem = exception is SshConnectionException && exception.Message.Contains("Host key", StringComparison.OrdinalIgnoreCase)
                    ? SandboxSsh.HostKeyChanged
                    : exception.Message;
                _prepare = new SandboxPrepareStatus(ModelPullService.Failed, _prepare?.Step ?? "starting", null, problem, started);
            }
        });
        return true;
    }

    private static async Task<string?> PullAsync(DockerSandboxOptions options, string image)
    {
        TimeSpan timeout = TimeSpan.FromMinutes(15);
        if (options.Mode == SandboxMode.Local)
        {
            QuickProcess.Result? pull = await QuickProcess.RunAsync("docker", ["pull", image], timeout);
            return pull switch
            {
                null => "Docker is not installed on this computer.",
                { TimedOut: true } => $"Downloading {image} took longer than 15 minutes.",
                { ExitCode: not 0 } => FirstLine(pull.Error.Length > 0 ? pull.Error : pull.Output),
                _ => null
            };
        }

        using SshClient client = SandboxSsh.CreateClient(options);
        await client.ConnectAsync(CancellationToken.None);
        (int exit, string output, string error) = await RunRemoteAsync(client, $"{(options.UseSudo ? "sudo -n docker" : "docker")} pull {image}", timeout, CancellationToken.None);
        client.Disconnect();
        return exit == 0 ? null : FirstLine(error.Length > 0 ? error : output);
    }

    private static async Task<(int Exit, string Output, string Error)> RunRemoteAsync(SshClient client, string commandText, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using SshCommand command = client.CreateCommand(commandText);
        command.CommandTimeout = timeout;
        try
        {
            await command.ExecuteAsync(cancellationToken);
        }
        catch (SshOperationTimeoutException)
        {
            return (-1, string.Empty, $"'{commandText}' did not finish within {timeout.TotalSeconds:0} seconds.");
        }

        return (command.ExitStatus ?? -1, command.Result.Trim(), command.Error.Trim());
    }
}
