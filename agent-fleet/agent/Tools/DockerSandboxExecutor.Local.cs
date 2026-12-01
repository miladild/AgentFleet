using System.Diagnostics;
using System.Text;

namespace AgentFleet;

internal sealed partial class DockerSandboxExecutor
{
    private async Task<SandboxExecutionResult> ExecuteLocalAsync(
        List<string> dockerArguments,
        string containerName,
        string code,
        CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = LocalStartInfo(dockerArguments) };
        if (TryStartLocal(process) is { } startError)
        {
            return startError;
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_options.ExecutionTimeout);

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        await WriteCodeToStdinAsync(process, code);

        if (!await WaitForLocalExitAsync(process, containerName, timeoutSource, cancellationToken))
        {
            return TimeoutResult();
        }

        string output = await stdoutTask;
        string error = await stderrTask;
        return FinishedResult(process.ExitCode, output, error);
    }

    private static SandboxExecutionResult? TryStartLocal(Process process)
    {
        try
        {
            process.Start();
            return null;
        }
        catch (Exception exception)
        {
            return new SandboxExecutionResult(false, string.Empty, null, false,
                $"Could not start docker: {exception.Message}. Is Docker installed and running on the hub?");
        }
    }

    private static async Task WriteCodeToStdinAsync(Process process, string code)
    {
        try
        {
            await process.StandardInput.WriteAsync(code);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The container can exit before it reads everything; its output says why.
        }
    }

    // False when the time limit ran out; the container is then killed.
    private async Task<bool> WaitForLocalExitAsync(
        Process process,
        string containerName,
        CancellationTokenSource timeoutSource,
        CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
            return true;
        }
        catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            LogTimeout(containerName);
            TryKill(process);
            await KillLocalContainerAsync(containerName);
            return false;
        }
    }

    private ProcessStartInfo LocalStartInfo(List<string> dockerArguments)
    {
        var startInfo = new ProcessStartInfo("docker")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (string argument in dockerArguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }


    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // Already gone.
        }
    }

    private async Task KillLocalContainerAsync(string containerName)
    {
        try
        {
            using Process? kill = Process.Start(new ProcessStartInfo("docker", ["kill", containerName])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (kill is not null)
            {
                await kill.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token);
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Failed to force-kill sandbox container {Container}; it may still be running.",
                containerName);
        }
    }

}
