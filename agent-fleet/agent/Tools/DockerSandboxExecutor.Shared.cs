namespace AgentFleet;

/// <summary>
/// Helpers shared by the local and SSH paths of the sandbox executor: the timeout log line and the result shapes.
/// </summary>
internal sealed partial class DockerSandboxExecutor
{
    private void LogTimeout(string containerName) =>
        _logger.LogWarning("Sandbox execution {Container} exceeded {Timeout}s; killing it.",
            containerName, _options.ExecutionTimeout.TotalSeconds);


    private SandboxExecutionResult TimeoutResult() =>
        new(false, string.Empty, null, true,
            $"Execution exceeded the {_options.ExecutionTimeout.TotalSeconds}s sandbox timeout and was killed.");

    private static SandboxExecutionResult FinishedResult(int exitCode, string output, string error) =>
        new(
            Succeeded: exitCode == 0,
            Output: string.IsNullOrEmpty(error) ? output : $"{output}\n--- stderr ---\n{error}",
            ExitCode: exitCode,
            TimedOut: false,
            Error: null);

}
