namespace AgentFleet;

/// <summary>
/// The hub's side of the tool operations: the project on this machine, used when no plan step has a worker session. The file
/// tools are the shared <see cref="FileTools"/> over the hub's own disk (<see cref="HubFileStorage"/>, unsandboxed by design), the
/// same ones a worker runs.
/// </summary>
internal sealed class HubWorkspaceTools : IWorkspaceTools
{
    /// <summary>The shared hub instance. It holds no state; the shell options and logger arrive with each shell call.</summary>
    public static readonly HubWorkspaceTools Instance = new();

    private static readonly FileTools Files = new(new HubFileStorage());

    private HubWorkspaceTools()
    {
    }

    /// <inheritdoc />
    public Task<string> ReadFileAsync(string path, int? startLine, int? endLine, CancellationToken cancellationToken) =>
        Files.ReadFileAsync(path, startLine, endLine, cancellationToken);

    /// <inheritdoc />
    public Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken) =>
        Files.WriteFileAsync(path, content, cancellationToken);

    /// <inheritdoc />
    public Task<string> EditFileAsync(string path, string oldText, string newText, bool? replaceAll, CancellationToken cancellationToken) =>
        Files.EditFileAsync(path, oldText, newText, replaceAll, cancellationToken);

    /// <inheritdoc />
    public string ListDirectory(string path) => Files.ListDirectory(path);

    /// <inheritdoc />
    public string FindFiles(string pattern, string? path) => Files.FindFiles(pattern, path);

    /// <inheritdoc />
    public string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase) =>
        Files.SearchFiles(pattern, path, fileGlob, ignoreCase);

    /// <inheritdoc />
    public Task<string> RunGitCommandAsync(string repositoryPath, string arguments, HubShellOptions options, ILogger logger, CancellationToken cancellationToken) =>
        CommandTempFolders.RunInScopeAsync(() => HubShellTools.RunGitCommandAsync(repositoryPath, arguments, options, logger, cancellationToken));

    /// <summary>
    /// Runs a command line on the hub with a temp folder of its own: a plan run's commands under the run's temp root, a chat call's
    /// under a root of its own that is removed afterwards, so a test that deletes its temp folder cannot delete the machine's.
    /// </summary>
    public Task<string> RunCommandAsync(string command, string? workingDirectory, HubShellOptions options, ILogger logger, CancellationToken cancellationToken) =>
        CommandTempFolders.RunInScopeAsync(() =>
            HubShellTools.RunCommandAsync(command, workingDirectory, new HubShellSettings(options, logger), cancellationToken,
                // A command that carries the fleet's own preload is ended once the preload reports an open handle (see OpenHandlePreload).
                OpenHandlePreload.IsLoadedBy(command) ? OpenHandlePreload.IsMarkerLine : null));

    /// <inheritdoc />
    public string ProjectOverview(string path, int? depth) => Files.ProjectOverview(path, depth);

    /// <inheritdoc />
    public string MoveFile(string source, string destination, bool? overwrite) => Files.MoveFile(source, destination, overwrite);

    /// <inheritdoc />
    public string DeleteFile(string path) => Files.DeleteFile(path);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> DeleteLeftoverBatchAsync(IReadOnlyList<string> files, IReadOnlyList<string> folders, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            var removed = new List<string>();
            foreach (string file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Files.DeleteFile(file).StartsWith("Deleted ", StringComparison.Ordinal))
                {
                    removed.Add(file);
                }
            }

            foreach (string folder in folders)
            {
                Files.DeleteFile(folder);
            }

            return removed;
        }, cancellationToken);
}
