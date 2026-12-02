namespace AgentFleet;

/// <summary>Adapters that let the worker session serve the shared workspace tool interface.</summary>
internal sealed partial class WorkerWorkspaceSession
{
    /// <summary>Runs a git command on the worker; the hub's shell options and logger do not apply, since the worker has its own timeout and account.</summary>
    Task<string> IWorkspaceTools.RunGitCommandAsync(string repositoryPath, string arguments, HubShellOptions options, ILogger logger, CancellationToken cancellationToken) =>
        RunGitCommandAsync(repositoryPath, arguments, cancellationToken);

    /// <summary>Runs a shell command on the worker; the hub's shell options and logger do not apply, since the worker has its own timeout and account.</summary>
    Task<string> IWorkspaceTools.RunCommandAsync(string command, string? workingDirectory, HubShellOptions options, ILogger logger, CancellationToken cancellationToken) =>
        RunCommandAsync(command, workingDirectory, cancellationToken);
}
