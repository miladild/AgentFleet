using Renci.SshNet;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>
/// Prepares the Docker sandbox in the background: pulls the images, runs a smoke test and reports each step.
/// </summary>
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
            if (_prepare?.State == JobState.Running.ToWire())
            {
                return false;
            }

            _prepare = new SandboxPrepareStatus(JobState.Running.ToWire(), "starting", null, null, DateTimeOffset.UtcNow);
        }

        _ = Task.Run(() => RunPrepareAsync(options, logger));
        return true;
    }

    private static async Task RunPrepareAsync(DockerSandboxOptions options, ILogger logger)
    {
        DateTimeOffset started = _prepare!.StartedAtUtc;
        try
        {
            _prepare = await PullImagesAsync(options, started) ?? await RunSmokeTestAsync(options, logger, started);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Preparing the sandbox failed.");
            string problem = exception is SshConnectionException && exception.Message.Contains("Host key", StringComparison.OrdinalIgnoreCase)
                ? SshHostKey.HostKeyChanged
                : exception.Message;
            _prepare = new SandboxPrepareStatus(JobState.Failed.ToWire(), _prepare?.Step ?? "starting", null, problem, started);
        }
    }

    // The failed status when an image could not be downloaded, or null when all of them are there.
    private static async Task<SandboxPrepareStatus?> PullImagesAsync(DockerSandboxOptions options, DateTimeOffset started)
    {
        foreach (string image in Images)
        {
            ReportPrepareStep($"downloading {image}", started);
            string? problem = await PullAsync(options, image);
            if (problem is not null)
            {
                return new SandboxPrepareStatus(JobState.Failed.ToWire(), $"downloading {image}", null, problem, started);
            }
        }

        return null;
    }

    private static async Task<SandboxPrepareStatus> RunSmokeTestAsync(DockerSandboxOptions options, ILogger logger, DateTimeOffset started)
    {
        ReportPrepareStep("running a test snippet", started);
        var executor = new DockerSandboxExecutor(options, logger);
        SandboxExecutionResult result = await executor.ExecuteAsync("python", "print('hello from the sandbox')", CancellationToken.None);
        return result.Succeeded && result.Output.Contains("hello from the sandbox", StringComparison.Ordinal)
            ? new SandboxPrepareStatus(JobState.Done.ToWire(), "done", result.Output.Trim(), null, started)
            : new SandboxPrepareStatus(JobState.Failed.ToWire(), "running a test snippet", result.Output, result.Error ?? $"Exit code {result.ExitCode}.", started);
    }

    private static void ReportPrepareStep(string step, DateTimeOffset started) =>
        _prepare = new SandboxPrepareStatus(JobState.Running.ToWire(), step, null, null, started);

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
