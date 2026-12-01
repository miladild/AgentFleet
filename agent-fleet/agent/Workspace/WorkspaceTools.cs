namespace AgentFleet;

/// <summary>One dispatch point keeps normal chat on the hub and approved plan tools on their selected worker.</summary>
internal static class WorkspaceTools
{
    public static Task<string> ReadFileAsync(string path, int? startLine, int? endLine, CancellationToken cancellationToken) =>
        WorkerWorkspaceContext.Current is { } worker
            ? worker.ReadFileAsync(path, startLine, endLine, cancellationToken)
            : HubFileSystemTools.ReadFileAsync(path, startLine, endLine, cancellationToken);

    // The placeholder the runner puts where it shortened old tool output (see ContextSizeChatClient.RemovedMarker) is not part
    // of any file. A small model that copied it into a write was left with a file cut off after its first lines, found only
    // when the check failed on a syntax error. Refusing the write says what is wrong at once.
    internal static bool CarriesHistoryPlaceholder(string? text) =>
        text?.Contains(ContextSizeChatClient.RemovedMarker, StringComparison.Ordinal) == true;

    internal static string HistoryPlaceholderRefusal(string path) =>
        $"Error: nothing was written to {path}. The text contains \"{ContextSizeChatClient.RemovedMarker}\", which only stands in for old " +
        "output in this conversation and is not part of any file. Write the complete, real content (read the file first if you need it).";

    public static Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken) =>
        CarriesHistoryPlaceholder(content)
            ? Task.FromResult(HistoryPlaceholderRefusal(path))
            : WorkerWorkspaceContext.Current is { } worker
                ? WithEditCheck(path, cancellationToken, token => worker.WriteFileAsync(path, content, token))
                : HubFileSystemTools.WriteFileAsync(path, content, cancellationToken);

    public static Task<string> EditFileAsync(string path, string oldText, string newText, bool? replaceAll, CancellationToken cancellationToken) =>
        CarriesHistoryPlaceholder(newText)
            ? Task.FromResult(HistoryPlaceholderRefusal(path))
            : WorkerWorkspaceContext.Current is { } worker
                ? WithEditCheck(path, cancellationToken, token => worker.EditFileAsync(path, oldText, newText, replaceAll, token))
                : HubFileSystemTools.EditFileAsync(path, oldText, newText, replaceAll, cancellationToken);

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

    public static string ListDirectory(string path) =>
        WorkerWorkspaceContext.Current is { } worker ? worker.ListDirectory(path) : HubFileSystemTools.ListDirectory(path);

    public static string FindFiles(string pattern, string? path) =>
        WorkerWorkspaceContext.Current is { } worker ? worker.FindFiles(pattern, path) : HubFileSystemTools.FindFiles(pattern, path);

    public static string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase) =>
        WorkerWorkspaceContext.Current is { } worker ? worker.SearchFiles(pattern, path, fileGlob, ignoreCase) : HubFileSystemTools.SearchFiles(pattern, path, fileGlob, ignoreCase);

    public static Task<string> RunGitCommandAsync(string repositoryPath, string arguments, HubShellOptions options, ILogger logger, CancellationToken cancellationToken) =>
        WorkerWorkspaceContext.Current is { } worker
            ? worker.RunGitCommandAsync(repositoryPath, arguments, cancellationToken)
            : HubShellTools.RunGitCommandAsync(repositoryPath, arguments, options, logger, cancellationToken);

    public static Task<string> RunCommandAsync(string command, string? workingDirectory, HubShellOptions options, ILogger logger, CancellationToken cancellationToken) =>
        WorkerWorkspaceContext.Current is { } worker
            ? worker.RunCommandAsync(command, workingDirectory, cancellationToken)
            : HubShellTools.RunCommandAsync(command, workingDirectory, new HubShellSettings(options, logger), cancellationToken,
                // A command that carries the fleet's own preload is ended once the preload reports an open handle (see OpenHandlePreload).
                OpenHandlePreload.IsLoadedBy(command) ? OpenHandlePreload.IsMarkerLine : null);

    public static string ProjectOverview(string path, int? depth) =>
        WorkerWorkspaceContext.Current is { } worker ? worker.ProjectOverview(path, depth) : ProjectTools.ProjectOverview(path, depth);

    public static string MoveFile(string source, string destination, bool? overwrite)
    {
        if (WorkerWorkspaceContext.Current is not { } worker) return ProjectTools.MoveFile(source, destination, overwrite);
        // The edit check follows writes and edits only; after a move its picture of the project is out of date.
        EditCheckContext.Current?.Disable("a file was moved or deleted");
        return worker.MoveFile(source, destination, overwrite);
    }

    public static string DeleteFile(string path)
    {
        if (WorkerWorkspaceContext.Current is not { } worker) return ProjectTools.DeleteFile(path);
        EditCheckContext.Current?.Disable("a file was moved or deleted");
        return worker.DeleteFile(path);
    }
}
