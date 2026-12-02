using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The built-in tools, one file per group. This part builds the tools that read, change and run things in the local project.
/// </summary>
internal static partial class BuiltInTools
{
    // Tools that look at files and folders in the local project without changing them.
    private static Dictionary<string, AITool> CreateFileReadingTools(Dictionary<string, string> toolDescriptions) => new(StringComparer.Ordinal)
    {
        ["read_file"] = AIFunctionFactory.Create(
            (string path, int? startLine = null, int? endLine = null, CancellationToken cancellationToken = default) =>
                WorkspaceTools.ReadFileAsync(path, startLine, endLine, cancellationToken),
            name: "read_file",
            description: toolDescriptions["read_file"]),

        ["find_files"] = AIFunctionFactory.Create(
            (string pattern, string? path = null) => WorkspaceTools.FindFiles(pattern, path),
            name: "find_files",
            description: toolDescriptions["find_files"]),

        ["search_files"] = AIFunctionFactory.Create(
            (string pattern, string? path = null, string? fileGlob = null, bool? ignoreCase = null) =>
                WorkspaceTools.SearchFiles(pattern, path, fileGlob, ignoreCase),
            name: "search_files",
            description: toolDescriptions["search_files"]),

        ["list_directory"] = AIFunctionFactory.Create(
            (string path) => WorkspaceTools.ListDirectory(path),
            name: "list_directory",
            description: toolDescriptions["list_directory"]),

        ["project_overview"] = AIFunctionFactory.Create(
            ([Description("The project's folder")] string path, [Description("How many folder levels to show, 1 to 6 (default 3)")] int? depth = null) =>
                WorkspaceTools.ProjectOverview(path, depth),
            name: "project_overview",
            description: toolDescriptions["project_overview"]),
    };

    // Tools that change files in the local project.
    private static Dictionary<string, AITool> CreateFileChangingTools(Dictionary<string, string> toolDescriptions) => new(StringComparer.Ordinal)
    {
        ["edit_file"] = AIFunctionFactory.Create(
            (string path, string oldText, string newText, bool? replaceAll = null, CancellationToken cancellationToken = default) =>
                WorkspaceTools.EditFileAsync(path, oldText, newText, replaceAll, cancellationToken),
            name: "edit_file",
            description: toolDescriptions["edit_file"]),

        ["write_file"] = AIFunctionFactory.Create(
            (string path, string content, CancellationToken cancellationToken) =>
                WorkspaceTools.WriteFileAsync(path, content, cancellationToken),
            name: "write_file",
            description: toolDescriptions["write_file"]),

        ["move_file"] = AIFunctionFactory.Create(
            (string source, string destination, bool? overwrite = null) => WorkspaceTools.MoveFile(source, destination, overwrite),
            name: "move_file",
            description: toolDescriptions["move_file"]),

        ["delete_file"] = AIFunctionFactory.Create(
            (string path) => WorkspaceTools.DeleteFile(path),
            name: "delete_file",
            description: toolDescriptions["delete_file"]),
    };

    // Tools that run git and other commands in the local project.
    private static Dictionary<string, AITool> CreateCommandTools(
        Dictionary<string, string> toolDescriptions,
        HubShellOptions shellOptions,
        Microsoft.Extensions.Logging.ILogger shellLogger) => new(StringComparer.Ordinal)
    {
        ["run_git_command"] = AIFunctionFactory.Create(
            (string repositoryPath, string arguments, CancellationToken cancellationToken) =>
                WorkspaceTools.RunGitCommandAsync(repositoryPath, arguments, shellOptions, shellLogger, cancellationToken),
            name: "run_git_command",
            description: toolDescriptions["run_git_command"]),

        ["run_command"] = AIFunctionFactory.Create(
            (string command, string? workingDirectory = null, CancellationToken cancellationToken = default) =>
                WorkspaceTools.RunCommandAsync(command, workingDirectory, shellOptions, shellLogger, cancellationToken),
            name: "run_command",
            description: toolDescriptions["run_command"]),
    };
}
