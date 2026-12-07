namespace AgentFleet;

/// <summary>The tool operations that run either on the hub's project or on the worker session of a plan step.</summary>
internal interface IWorkspaceTools
{
    /// <summary>Reads a file, optionally a line range, from the project the tool runs in.</summary>
    Task<string> ReadFileAsync(string path, int? startLine, int? endLine, CancellationToken cancellationToken);

    /// <summary>Writes a whole file in the project the tool runs in.</summary>
    Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken);

    /// <summary>Replaces text in a file in the project the tool runs in.</summary>
    Task<string> EditFileAsync(string path, string oldText, string newText, bool? replaceAll, CancellationToken cancellationToken);

    /// <summary>Lists the entries of a folder.</summary>
    string ListDirectory(string path);

    /// <summary>Finds files whose names match a pattern.</summary>
    string FindFiles(string pattern, string? path);

    /// <summary>Searches file contents for a pattern.</summary>
    string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase);

    /// <summary>Runs a git command in a repository. The hub uses the shell options and logger; a worker session ignores them.</summary>
    Task<string> RunGitCommandAsync(string repositoryPath, string arguments, HubShellOptions options, ILogger logger, CancellationToken cancellationToken);

    /// <summary>Runs a shell command. The hub uses the shell options and logger; a worker session ignores them.</summary>
    Task<string> RunCommandAsync(string command, string? workingDirectory, HubShellOptions options, ILogger logger, CancellationToken cancellationToken);

    /// <summary>Describes the project layout down to a depth.</summary>
    string ProjectOverview(string path, int? depth);

    /// <summary>Moves a file or folder.</summary>
    string MoveFile(string source, string destination, bool? overwrite);

    /// <summary>Deletes a file or folder.</summary>
    string DeleteFile(string path);

    /// <summary>
    /// Removes the files a test run left behind (full paths in the hub project), then the folders that are empty, without blocking the
    /// caller per file. Returns the files that were removed. A worker does the whole batch in a few remote commands.
    /// </summary>
    Task<IReadOnlyList<string>> DeleteLeftoverBatchAsync(IReadOnlyList<string> files, IReadOnlyList<string> folders, CancellationToken cancellationToken);
}
