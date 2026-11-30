using System.ComponentModel;
using Microsoft.Extensions.AI;

namespace AgentFleet;

internal static partial class BuiltInTools
{
    // Tools that read, change and run things in the local project.
    private static Dictionary<string, AITool> CreateWorkspaceTools(
        Dictionary<string, string> toolDescriptions,
        HubShellOptions shellOptions,
        Microsoft.Extensions.Logging.ILogger shellLogger)
    {
        AITool readFileTool = AIFunctionFactory.Create(
            (string path, int? startLine = null, int? endLine = null, CancellationToken cancellationToken = default) =>
                WorkspaceTools.ReadFileAsync(path, startLine, endLine, cancellationToken),
            name: "read_file",
            description: toolDescriptions["read_file"]);

        AITool editFileTool = AIFunctionFactory.Create(
            (string path, string oldText, string newText, bool? replaceAll = null, CancellationToken cancellationToken = default) =>
                WorkspaceTools.EditFileAsync(path, oldText, newText, replaceAll, cancellationToken),
            name: "edit_file",
            description: toolDescriptions["edit_file"]);

        AITool findFilesTool = AIFunctionFactory.Create(
            (string pattern, string? path = null) => WorkspaceTools.FindFiles(pattern, path),
            name: "find_files",
            description: toolDescriptions["find_files"]);

        AITool searchFilesTool = AIFunctionFactory.Create(
            (string pattern, string? path = null, string? fileGlob = null, bool? ignoreCase = null) =>
                WorkspaceTools.SearchFiles(pattern, path, fileGlob, ignoreCase),
            name: "search_files",
            description: toolDescriptions["search_files"]);

        AITool writeFileTool = AIFunctionFactory.Create(
            (string path, string content, CancellationToken cancellationToken) =>
                WorkspaceTools.WriteFileAsync(path, content, cancellationToken),
            name: "write_file",
            description: toolDescriptions["write_file"]);

        AITool listDirectoryTool = AIFunctionFactory.Create(
            (string path) => WorkspaceTools.ListDirectory(path),
            name: "list_directory",
            description: toolDescriptions["list_directory"]);

        AITool runGitCommandTool = AIFunctionFactory.Create(
            (string repositoryPath, string arguments, CancellationToken cancellationToken) =>
                WorkspaceTools.RunGitCommandAsync(repositoryPath, arguments, shellOptions, shellLogger, cancellationToken),
            name: "run_git_command",
            description: toolDescriptions["run_git_command"]);

        AITool runCommandTool = AIFunctionFactory.Create(
            (string command, string? workingDirectory = null, CancellationToken cancellationToken = default) =>
                WorkspaceTools.RunCommandAsync(command, workingDirectory, shellOptions, shellLogger, cancellationToken),
            name: "run_command",
            description: toolDescriptions["run_command"]);
        AITool projectOverviewTool = AIFunctionFactory.Create(
            ([Description("The project's folder")] string path, [Description("How many folder levels to show, 1 to 6 (default 3)")] int? depth = null) =>
                WorkspaceTools.ProjectOverview(path, depth),
            name: "project_overview",
            description: toolDescriptions["project_overview"]);

        AITool moveFileTool = AIFunctionFactory.Create(
            (string source, string destination, bool? overwrite = null) => WorkspaceTools.MoveFile(source, destination, overwrite),
            name: "move_file",
            description: toolDescriptions["move_file"]);

        AITool deleteFileTool = AIFunctionFactory.Create(
            (string path) => WorkspaceTools.DeleteFile(path),
            name: "delete_file",
            description: toolDescriptions["delete_file"]);
        return new Dictionary<string, AITool>(StringComparer.Ordinal)
        {
            ["read_file"] = readFileTool,
            ["edit_file"] = editFileTool,
            ["find_files"] = findFilesTool,
            ["search_files"] = searchFilesTool,
            ["write_file"] = writeFileTool,
            ["list_directory"] = listDirectoryTool,
            ["run_git_command"] = runGitCommandTool,
            ["run_command"] = runCommandTool,
            ["project_overview"] = projectOverviewTool,
            ["move_file"] = moveFileTool,
            ["delete_file"] = deleteFileTool,
        };
    }
}
