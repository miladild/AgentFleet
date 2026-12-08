using static AgentFleet.WorkerPathRules;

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

    /// <summary>
    /// Moves or renames a file or folder on the worker. An existing destination is replaced only when overwrite is true.
    /// </summary>
    public string MoveFile(string source, string destination, bool? overwrite)
    {
        if (FrozenRefusal(covering: true, source, destination) is { } frozenRefusal) return frozenRefusal;
        string from = _files.ResolveRemotePath(source), to = _files.ResolveRemotePath(destination); Audit("move_file");
        lock (_connection.Sftp!)
        {
            if (!_connection.Sftp!.Exists(from)) return $"Error: not found in worker workspace: {source}";
            if (_connection.Sftp.Exists(to) && overwrite != true) return $"Error: destination already exists: {destination}";
            _files.CreateDirectoryTree(Parent(to));
            if (_connection.Sftp.Exists(to) && overwrite == true) _files.DeleteTree(to);
            _connection.Sftp.RenameFile(from, to);
            return $"Moved {source} to {destination} on worker {Machine}.";
        }
    }

    /// <summary>
    /// Deletes a file on the worker, or an empty folder. A folder that still has contents is refused.
    /// </summary>
    public string DeleteFile(string path)
    {
        if (FrozenRefusal(covering: true, path) is { } frozenRefusal) return frozenRefusal;
        string remote = _files.ResolveRemotePath(path); Audit("delete_file");
        lock (_connection.Sftp!)
        {
            if (!_connection.Sftp!.Exists(remote)) return $"Error: not found in worker workspace: {path}";
            if (_connection.Sftp.GetAttributes(remote).IsDirectory)
            {
                if (_connection.Sftp.ListDirectory(remote).Any(file => file.Name is not ("." or ".."))) return "Error: delete_file removes only empty folders.";
                _connection.Sftp.DeleteDirectory(remote);
            }
            else _connection.Sftp.DeleteFile(remote);
            return $"Deleted {path} on worker {Machine}.";
        }
    }

    /// <summary>
    /// Lists the project folder on the worker as an indented tree to the given depth, skipping build and dependency folders. The list stops at 350 lines.
    /// </summary>
    public string ProjectOverview(string path, int? depth)
    {
        string root = _files.ResolveRemotePath(path); Audit("project_overview");
        int maxDepth = Math.Clamp(depth ?? 3, 1, 6);
        lock (_connection.Sftp!)
        {
            if (!_connection.Sftp!.Exists(root) || !_connection.Sftp.GetAttributes(root).IsDirectory) return $"Error: project folder not found in worker workspace: {path}";
            var lines = new List<string> { $"Worker {Machine}: {root}" };
            AddTree(root, 0, maxDepth, "");
            return string.Join('\n', lines.Take(350));

            void AddTree(string directory, int level, int limit, string indent)
            {
                if (lines.Count >= 350 || level >= limit) return;
                foreach (var entry in _connection.Sftp.ListDirectory(directory).Where(item => item.Name is not ("." or ".."))
                             .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (entry.IsDirectory && SkippedDirectories.Contains(entry.Name)) continue;
                    lines.Add(indent + entry.Name + (entry.IsDirectory ? "/" : string.Empty));
                    if (entry.IsDirectory) AddTree(entry.FullName, level + 1, limit, indent + "  ");
                    if (lines.Count >= 350) return;
                }
            }
        }
    }
}
