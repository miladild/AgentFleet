namespace AgentFleet;

/// <summary>
/// The file tools a model calls on the worker: read, write, edit, list, find, search, move, delete and project overview.
/// </summary>
internal sealed partial class WorkerWorkspaceSession
{
    /// <summary>Reads a file from the worker's project, optionally only a range of lines (see <see cref="FileTools.ReadFileAsync"/>).</summary>
    public Task<string> ReadFileAsync(string path, int? startLine, int? endLine, CancellationToken cancellationToken) =>
        _fileTools.ReadFileAsync(path, startLine, endLine, cancellationToken);

    /// <summary>Writes a file on the worker; a frozen test file is refused (see <see cref="FileTools.WriteFileAsync"/>).</summary>
    public Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken) =>
        _fileTools.WriteFileAsync(path, content, cancellationToken);

    /// <summary>Replaces exact text in a file on the worker (see <see cref="FileTools.EditFileAsync"/>).</summary>
    public Task<string> EditFileAsync(string path, string oldText, string newText, bool? replaceAll, CancellationToken cancellationToken) =>
        _fileTools.EditFileAsync(path, oldText, newText, replaceAll, cancellationToken);

    /// <summary>Lists the entries of a folder on the worker (see <see cref="FileTools.ListDirectory"/>).</summary>
    public string ListDirectory(string path) => _fileTools.ListDirectory(path);

    /// <summary>Finds files on the worker by glob (see <see cref="FileTools.FindFiles"/>).</summary>
    public string FindFiles(string pattern, string? path) => _fileTools.FindFiles(pattern, path);

    /// <summary>Searches file contents on the worker (see <see cref="FileTools.SearchFiles"/>).</summary>
    public string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase) =>
        _fileTools.SearchFiles(pattern, path, fileGlob, ignoreCase);

    /// <summary>Moves or renames a file or folder on the worker (see <see cref="FileTools.MoveFile"/>).</summary>
    public string MoveFile(string source, string destination, bool? overwrite) => _fileTools.MoveFile(source, destination, overwrite);

    /// <summary>Deletes a file or an empty folder on the worker (see <see cref="FileTools.DeleteFile"/>).</summary>
    public string DeleteFile(string path) => _fileTools.DeleteFile(path);

    /// <summary>Shows the project folder on the worker at a glance (see <see cref="FileTools.ProjectOverview"/>).</summary>
    public string ProjectOverview(string path, int? depth) => _fileTools.ProjectOverview(path, depth);
}
