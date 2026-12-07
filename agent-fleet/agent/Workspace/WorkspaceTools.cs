namespace AgentFleet;

/// <summary>One dispatch point keeps normal chat on the hub and approved plan tools on their selected worker.</summary>
internal static class WorkspaceTools
{
    /// <summary>The worker session of the running plan step, or the shared hub instance.</summary>
    private static IWorkspaceTools Current => WorkerWorkspaceContext.Current ?? (IWorkspaceTools)HubWorkspaceTools.Instance;

    /// <summary>Reads a file, optionally a line range, through the selected workspace.</summary>
    public static Task<string> ReadFileAsync(string path, int? startLine, int? endLine, CancellationToken cancellationToken) =>
        Current.ReadFileAsync(path, startLine, endLine, cancellationToken);

    // The placeholder the runner puts where it shortened old tool output (see ContextSizeChatClient.RemovedMarker) is not part
    // of any file. A small model that copied it into a write was left with a file cut off after its first lines, found only
    // when the check failed on a syntax error. Refusing the write says what is wrong at once.
    /// <summary>True when the text contains the runner's shortening placeholder, which is never file content.</summary>
    internal static bool CarriesHistoryPlaceholder(string? text) =>
        text?.Contains(ContextSizeChatClient.RemovedMarker, StringComparison.Ordinal) == true;

    /// <summary>The refusal reply for a write that carries the shortening placeholder.</summary>
    internal static string HistoryPlaceholderRefusal(string path) =>
        $"Error: nothing was written to {path}. The text contains \"{ContextSizeChatClient.RemovedMarker}\", which only stands in for old " +
        "output in this conversation and is not part of any file. Write the complete, real content (read the file first if you need it).";

    /// <summary>Writes a whole file through the selected workspace, refusing placeholder text.</summary>
    public static Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (CarriesHistoryPlaceholder(content)) return Task.FromResult(HistoryPlaceholderRefusal(path));
        IWorkspaceTools tools = Current;
        return tools is WorkerWorkspaceSession
            ? WithEditCheck(path, cancellationToken, token => tools.WriteFileAsync(path, content, token))
            : tools.WriteFileAsync(path, content, cancellationToken);
    }

    /// <summary>Replaces text in a file through the selected workspace, refusing placeholder text.</summary>
    public static Task<string> EditFileAsync(string path, string oldText, string newText, bool? replaceAll, CancellationToken cancellationToken)
    {
        if (CarriesHistoryPlaceholder(newText)) return Task.FromResult(HistoryPlaceholderRefusal(path));
        IWorkspaceTools tools = Current;
        return tools is WorkerWorkspaceSession
            ? WithEditCheck(path, cancellationToken, token => tools.EditFileAsync(path, oldText, newText, replaceAll, token))
            : tools.EditFileAsync(path, oldText, newText, replaceAll, cancellationToken);
    }

    // Without a gate in scope the edit is the same call as before. With one, the check runs before and after the edit; a reply
    // that starts with "Error:" changed nothing, so there is nothing to check.
    private static Task<string> WithEditCheck(string path, CancellationToken cancellationToken, Func<CancellationToken, Task<string>> edit) =>
        EditCheckContext.Current is { } gate ? CheckedEditAsync(gate, path, cancellationToken, edit) : edit(cancellationToken);

    private static async Task<string> CheckedEditAsync(EditCheckGate gate, string path, CancellationToken cancellationToken, Func<CancellationToken, Task<string>> edit)
    {
        await gate.BeforeMutationAsync(path, cancellationToken);
        string reply = await edit(cancellationToken);
        return reply.StartsWith("Error:", StringComparison.Ordinal) ? reply : await gate.AfterMutationAsync(path, reply, cancellationToken);
    }

    /// <summary>Lists a folder through the selected workspace.</summary>
    public static string ListDirectory(string path) => Current.ListDirectory(path);

    /// <summary>Finds files by name through the selected workspace.</summary>
    public static string FindFiles(string pattern, string? path) => Current.FindFiles(pattern, path);

    /// <summary>Searches file contents through the selected workspace.</summary>
    public static string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase) =>
        Current.SearchFiles(pattern, path, fileGlob, ignoreCase);

    /// <summary>Runs a git command through the selected workspace; the hub uses the shell options and logger.</summary>
    public static Task<string> RunGitCommandAsync(string repositoryPath, string arguments, HubShellOptions options, ILogger logger, CancellationToken cancellationToken) =>
        Current.RunGitCommandAsync(repositoryPath, arguments, options, logger, cancellationToken);

    /// <summary>Runs a shell command through the selected workspace; the hub uses the shell options and logger.</summary>
    public static Task<string> RunCommandAsync(string command, string? workingDirectory, HubShellOptions options, ILogger logger, CancellationToken cancellationToken) =>
        Current.RunCommandAsync(command, workingDirectory, options, logger, cancellationToken);

    /// <summary>Describes the project layout through the selected workspace.</summary>
    public static string ProjectOverview(string path, int? depth) => Current.ProjectOverview(path, depth);

    /// <summary>Moves a file through the selected workspace; a worker move ends the edit check's picture of the project.</summary>
    public static string MoveFile(string source, string destination, bool? overwrite)
    {
        IWorkspaceTools tools = Current;
        // The edit check follows writes and edits only; after a move its picture of the project is out of date.
        if (tools is WorkerWorkspaceSession) EditCheckContext.Current?.Disable("a file was moved or deleted");
        return tools.MoveFile(source, destination, overwrite);
    }

    /// <summary>Deletes a file through the selected workspace; a worker delete ends the edit check's picture of the project.</summary>
    public static string DeleteFile(string path)
    {
        IWorkspaceTools tools = Current;
        if (tools is WorkerWorkspaceSession) EditCheckContext.Current?.Disable("a file was moved or deleted");
        return tools.DeleteFile(path);
    }

    /// <summary>
    /// Deletes a file the fleet itself is clearing away (a file a test run left behind) through the selected workspace. Unlike
    /// <see cref="DeleteFile"/> it leaves the edit check on: the model deleted nothing, so the check's picture of the project is still right.
    /// </summary>
    public static string DeleteLeftoverFile(string path) => Current.DeleteFile(path);

    /// <summary>
    /// Deletes the files a test run left behind, and then the folders that are empty, through the selected workspace in one batch (a
    /// worker takes a few remote commands, not one round trip per file). Like <see cref="DeleteLeftoverFile"/> it leaves the edit check on.
    /// Returns the files that were removed.
    /// </summary>
    public static Task<IReadOnlyList<string>> DeleteLeftoverBatchAsync(IReadOnlyList<string> files, IReadOnlyList<string> folders, CancellationToken cancellationToken) =>
        Current.DeleteLeftoverBatchAsync(files, folders, cancellationToken);
}
