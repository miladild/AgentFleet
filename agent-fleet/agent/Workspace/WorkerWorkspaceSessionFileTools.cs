using System.Text.RegularExpressions;
using Renci.SshNet.Common;

namespace AgentFleet;

/// <summary>
/// The file tools a model calls on the worker: read, write, edit, list, find, search, move, delete and project overview.
/// </summary>
internal sealed partial class WorkerWorkspaceSession
{
    /// <summary>
    /// Reads a file from the worker's project, optionally only a range of lines, and cuts long text so it fits the reply.
    /// </summary>
    public async Task<string> ReadFileAsync(string path, int? startLine, int? endLine, CancellationToken cancellationToken)
    {
        string remote = ResolveRemotePath(path);
        Audit("read_file");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!RemoteFileExists(remote)) return $"Error: file not found in worker workspace: {path}";
            string content = await ReadRemoteFileAsync(remote, cancellationToken);
            if (startLine is null && endLine is null) return Truncate(content);
            if (!FileToolText.TrySliceLines(content, startLine, endLine, out string shown)) return shown;
            return Truncate(shown);
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Writes a file on the worker. A frozen test file is refused, and a file that already has exactly this content is left alone.
    /// </summary>
    public async Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (FrozenRefusal(covering: false, path) is { } frozenRefusal) return frozenRefusal;
        string remote = ResolveRemotePath(path); Audit("write_file");
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (RemoteFileExists(remote) && await ReadRemoteFileAsync(remote, cancellationToken) == content)
                return $"Unchanged: {path} already has exactly this content; nothing was written. Run the tests with run_command to see what actually fails.";

            await WriteRemoteFileAsync(remote, content, cancellationToken);
            return $"Wrote {content.Length} characters to {path} in worker workspace {Machine}.";
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Replaces old text with new text in a file on the worker. The old text must match one place, or every place when replaceAll is set.
    /// </summary>
    public async Task<string> EditFileAsync(string path, string oldText, string newText, bool? replaceAll, CancellationToken cancellationToken)
    {
        if (FrozenRefusal(covering: false, path) is { } frozenRefusal) return frozenRefusal;
        if (string.IsNullOrEmpty(oldText)) return "Error: oldText must not be empty.";
        // The whole file is read: the read tool's text is cut at 50,000 characters, and an edit written back from that cut text would drop the rest.
        string target = ResolveRemotePath(path);
        Audit("read_file");
        string? current = await ReadWholeFileAsync(target, cancellationToken);
        if (current is null)
        {
            return $"Error: file not found in worker workspace: {path}";
        }

        bool crlf = current.Contains("\r\n", StringComparison.Ordinal);
        string source = crlf ? NormalizeLines(current) : current;
        if (crlf) { oldText = NormalizeLines(oldText); newText = NormalizeLines(newText); }
        (RemoteEdit? edit, string? reply) = PlanRemoteEdit(path, source, oldText, newText);
        if (edit is null)
        {
            return reply!;
        }

        if (edit.Updated == source)
            return $"Unchanged: this edit changes nothing in {path} (oldText and newText are the same, or the file already contains the new text). The file is as it was. Run the tests with run_command to see what actually fails, or read the file and change something else.";
        if (edit.Count > 1 && replaceAll != true) return $"Error: oldText matches {edit.Count} places in {path}; include more surrounding lines or set replaceAll to true.";
        string updated = crlf ? edit.Updated.Replace("\n", "\r\n", StringComparison.Ordinal) : edit.Updated;
        Audit("edit_file");
        await WriteWholeFileAsync(target, updated, cancellationToken);
        return $"Edited {path}: replaced {(replaceAll == true ? edit.Count : 1)} occurrence(s) in worker workspace {Machine}{edit.Note}.";
    }

    // The whole text of a file, or null when it does not exist.
    private async Task<string?> ReadWholeFileAsync(string target, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            return RemoteFileExists(target) ? await ReadRemoteFileAsync(target, cancellationToken) : null;
        }
        finally { _gate.Release(); }
    }

    private async Task WriteWholeFileAsync(string target, string updated, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await WriteRemoteFileAsync(target, updated, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    // What an edit will write: how many places it changes, the whole new text and the note to add to the reply.
    private sealed record RemoteEdit(int Count, string Updated, string Note);

    // The edit, or the reply to give instead when the text is not there or is ambiguous.
    private static (RemoteEdit? Edit, string? Reply) PlanRemoteEdit(string path, string source, string oldText, string newText)
    {
        int count = CountOccurrences(source, oldText);
        if (count > 0)
        {
            return (new RemoteEdit(count, source.Replace(oldText, newText, StringComparison.Ordinal), string.Empty), null);
        }

        (int lenient, int start, int end) = EditMatching.FindLenient(source, oldText);
        if (lenient == 0) return (null, EditMatching.NotFoundReply(path, path, source, oldText));
        if (lenient > 1) return (null, EditMatching.AmbiguousReply(path, lenient));
        string updated = string.Concat(source.AsSpan(0, start), newText, source.AsSpan(end));
        return (new RemoteEdit(1, updated, ", " + EditMatching.LenientNote), null);
    }

    /// <summary>
    /// Lists the entries of a folder on the worker, sorted by name, with a slash after each folder.
    /// </summary>
    public string ListDirectory(string path)
    {
        string remote = ResolveRemotePath(path); Audit("list_directory");
        lock (_sftp!)
        {
            if (!_sftp!.Exists(remote) || !_sftp.GetAttributes(remote).IsDirectory) return $"Error: directory not found in worker workspace: {path}";
            string[] names = _sftp.ListDirectory(remote).Where(file => file.Name is not ("." or ".."))
                .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Select(file => file.Name + (file.IsDirectory ? "/" : string.Empty)).ToArray();
            return names.Length == 0 ? "(empty directory)" : string.Join('\n', names);
        }
    }

    /// <summary>
    /// Finds files whose name matches a glob, or whose project-relative path does when the pattern has a slash. Results are capped.
    /// </summary>
    public string FindFiles(string pattern, string? path)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return "Error: pattern must not be empty.";
        string remoteRoot = ResolveRemotePath(path); Audit("find_files");
        Regex matcher = GlobRegex(pattern);
        bool fullPath = pattern.Contains('/') || pattern.Contains('\\');
        string[] matches;
        lock (_sftp!)
        {
            if (!_sftp!.Exists(remoteRoot) || !_sftp.GetAttributes(remoteRoot).IsDirectory) return $"Error: directory not found in worker workspace: {path}";
            matches = EnumerateRemoteFiles(remoteRoot).Select(file => RelativeRemote(remoteRoot, file))
                .Where(relative => matcher.IsMatch(fullPath ? relative : BaseName(relative))).Take(FileToolText.MaxFoundPaths + 1).ToArray();
        }
        return matches.Length == 0 ? $"No files matching \"{pattern}\" in worker workspace {Machine}." : string.Join('\n', matches.Take(FileToolText.MaxFoundPaths)) + (matches.Length > FileToolText.MaxFoundPaths ? "\n[showing first 300]" : string.Empty);
    }

    /// <summary>
    /// Searches file contents for a regular expression and returns matching lines with their file and line number. Results are capped.
    /// </summary>
    public string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase)
    {
        Regex expression;
        try { expression = new Regex(pattern, (ignoreCase == true ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)); }
        catch (ArgumentException exception) { return $"Error: invalid regular expression: {exception.Message}"; }
        string remoteRoot = ResolveRemotePath(path); Audit("search_files");
        Regex? nameFilter = string.IsNullOrWhiteSpace(fileGlob) ? null : GlobRegex(fileGlob);
        var result = new List<string>();
        lock (_sftp!)
        {
            string[] files = _sftp!.Exists(remoteRoot) && !_sftp.GetAttributes(remoteRoot).IsDirectory
                ? [remoteRoot]
                : EnumerateRemoteFiles(remoteRoot).ToArray();
            foreach (string file in files)
            {
                if (nameFilter is not null && !nameFilter.IsMatch(BaseName(file))) continue;
                try
                {
                    var attributes = _sftp.GetAttributes(file);
                    if (attributes.Size > FileToolText.MaxSearchFileBytes) continue;
                    using var stream = _sftp.OpenRead(file);
                    using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
                    int lineNumber = 0;
                    while (reader.ReadLine() is { } line)
                    {
                        lineNumber++;
                        if (line.Contains('\0')) break;
                        if (!expression.IsMatch(line)) continue;
                        result.Add($"{RelativeRemote(remoteRoot, file)}:{lineNumber}: {line.Trim()}");
                        if (result.Count >= FileToolText.MaxSearchMatches) break;
                    }
                }
                catch (RegexMatchTimeoutException) { return "Error: the pattern took too long to match."; }
                catch (Exception exception) when (exception is IOException or SftpException) { }
                if (result.Count >= FileToolText.MaxSearchMatches) break;
            }
        }
        return result.Count == 0 ? $"No matches for /{pattern}/ in worker workspace {Machine}." : string.Join('\n', result) + (result.Count >= FileToolText.MaxSearchMatches ? "\n[stopped at 100 matches]" : string.Empty);
    }

    /// <summary>
    /// Moves or renames a file or folder on the worker. An existing destination is replaced only when overwrite is true.
    /// </summary>
    public string MoveFile(string source, string destination, bool? overwrite)
    {
        if (FrozenRefusal(covering: true, source, destination) is { } frozenRefusal) return frozenRefusal;
        string from = ResolveRemotePath(source), to = ResolveRemotePath(destination); Audit("move_file");
        lock (_sftp!)
        {
            if (!_sftp!.Exists(from)) return $"Error: not found in worker workspace: {source}";
            if (_sftp.Exists(to) && overwrite != true) return $"Error: destination already exists: {destination}";
            CreateDirectoryTree(Parent(to));
            if (_sftp.Exists(to) && overwrite == true) DeleteTree(to);
            _sftp.RenameFile(from, to);
            return $"Moved {source} to {destination} on worker {Machine}.";
        }
    }

    /// <summary>
    /// Deletes a file on the worker, or an empty folder. A folder that still has contents is refused.
    /// </summary>
    public string DeleteFile(string path)
    {
        if (FrozenRefusal(covering: true, path) is { } frozenRefusal) return frozenRefusal;
        string remote = ResolveRemotePath(path); Audit("delete_file");
        lock (_sftp!)
        {
            if (!_sftp!.Exists(remote)) return $"Error: not found in worker workspace: {path}";
            if (_sftp.GetAttributes(remote).IsDirectory)
            {
                if (_sftp.ListDirectory(remote).Any(file => file.Name is not ("." or ".."))) return "Error: delete_file removes only empty folders.";
                _sftp.DeleteDirectory(remote);
            }
            else _sftp.DeleteFile(remote);
            return $"Deleted {path} on worker {Machine}.";
        }
    }

    /// <summary>
    /// Lists the project folder on the worker as an indented tree to the given depth, skipping build and dependency folders. The list stops at 350 lines.
    /// </summary>
    public string ProjectOverview(string path, int? depth)
    {
        string root = ResolveRemotePath(path); Audit("project_overview");
        int maxDepth = Math.Clamp(depth ?? 3, 1, 6);
        lock (_sftp!)
        {
            if (!_sftp!.Exists(root) || !_sftp.GetAttributes(root).IsDirectory) return $"Error: project folder not found in worker workspace: {path}";
            var lines = new List<string> { $"Worker {Machine}: {root}" };
            AddTree(root, 0, maxDepth, "");
            return string.Join('\n', lines.Take(350));

            void AddTree(string directory, int level, int limit, string indent)
            {
                if (lines.Count >= 350 || level >= limit) return;
                foreach (var entry in _sftp.ListDirectory(directory).Where(item => item.Name is not ("." or ".."))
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
