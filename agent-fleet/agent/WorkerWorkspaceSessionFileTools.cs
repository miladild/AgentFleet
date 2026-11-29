using System.Text.RegularExpressions;
using Renci.SshNet.Common;

namespace AgentFleet;

// The file tools a model calls on the worker: read, write, edit, list, find, search, move, delete and project overview.
internal sealed partial class WorkerWorkspaceSession
{
    public async Task<string> ReadFileAsync(string path, int? startLine, int? endLine, CancellationToken cancellationToken)
    {
        string remote = ResolveRemotePath(path);
        Audit("read_file", path);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!RemoteFileExists(remote)) return $"Error: file not found in worker workspace: {path}";
            string content = await ReadRemoteFileAsync(remote, cancellationToken);
            if (startLine is null && endLine is null) return Truncate(content);
            string[] lines = content.Split('\n');
            int first = Math.Max(startLine ?? 1, 1), last = Math.Min(endLine ?? lines.Length, lines.Length);
            if (first > lines.Length) return $"Error: startLine {first} is past the end of the file ({lines.Length} lines).";
            if (last < first) return $"Error: endLine {last} is before startLine {first}.";
            return Truncate($"[lines {first}-{last} of {lines.Length}]\n" + string.Join("\n", lines[(first - 1)..last]).TrimEnd('\r'));
        }
        finally { _gate.Release(); }
    }

    public async Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (FrozenRefusal(covering: false, path) is { } frozenRefusal) return frozenRefusal;
        string remote = ResolveRemotePath(path); Audit("write_file", path);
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

    public async Task<string> EditFileAsync(string path, string oldText, string newText, bool? replaceAll, CancellationToken cancellationToken)
    {
        if (FrozenRefusal(covering: false, path) is { } frozenRefusal) return frozenRefusal;
        if (string.IsNullOrEmpty(oldText)) return "Error: oldText must not be empty.";
        // The whole file: the read tool's text is cut at 50,000 characters, and an edit written back from that text lost the rest.
        string target = ResolveRemotePath(path);
        string current;
        Audit("read_file", path);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!RemoteFileExists(target)) return $"Error: file not found in worker workspace: {path}";
            current = await ReadRemoteFileAsync(target, cancellationToken);
        }
        finally { _gate.Release(); }

        bool crlf = current.Contains("\r\n", StringComparison.Ordinal);
        string source = crlf ? NormalizeLines(current) : current;
        if (crlf) { oldText = NormalizeLines(oldText); newText = NormalizeLines(newText); }
        int count = CountOccurrences(source, oldText);
        string note = string.Empty;
        string updated;
        if (count == 0)
        {
            (int lenient, int start, int end) = EditMatching.FindLenient(source, oldText);
            if (lenient == 0) return EditMatching.NotFoundReply(path, path, source, oldText);
            if (lenient > 1) return EditMatching.AmbiguousReply(path, lenient);
            count = 1;
            updated = string.Concat(source.AsSpan(0, start), newText, source.AsSpan(end));
            note = ", " + EditMatching.LenientNote;
        }
        else
        {
            updated = source.Replace(oldText, newText, StringComparison.Ordinal);
        }
        if (updated == source)
            return $"Unchanged: this edit changes nothing in {path} (oldText and newText are the same, or the file already contains the new text). The file is as it was. Run the tests with run_command to see what actually fails, or read the file and change something else.";
        if (count > 1 && replaceAll != true) return $"Error: oldText matches {count} places in {path}; include more surrounding lines or set replaceAll to true.";
        if (crlf) updated = updated.Replace("\n", "\r\n", StringComparison.Ordinal);
        Audit("edit_file", path);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await WriteRemoteFileAsync(target, updated, cancellationToken);
            return $"Edited {path}: replaced {(replaceAll == true ? count : 1)} occurrence(s) in worker workspace {Machine}{note}.";
        }
        finally { _gate.Release(); }
    }

    public string ListDirectory(string path)
    {
        string remote = ResolveRemotePath(path); Audit("list_directory", path);
        lock (_sftp!)
        {
            if (!_sftp!.Exists(remote) || !_sftp.GetAttributes(remote).IsDirectory) return $"Error: directory not found in worker workspace: {path}";
            string[] names = _sftp.ListDirectory(remote).Where(file => file.Name is not ("." or ".."))
                .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Select(file => file.Name + (file.IsDirectory ? "/" : string.Empty)).ToArray();
            return names.Length == 0 ? "(empty directory)" : string.Join('\n', names);
        }
    }

    public string FindFiles(string pattern, string? path)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return "Error: pattern must not be empty.";
        string remoteRoot = ResolveRemotePath(path); Audit("find_files", $"{pattern} {path}");
        Regex matcher = GlobRegex(pattern);
        bool fullPath = pattern.Contains('/') || pattern.Contains('\\');
        string[] matches;
        lock (_sftp!)
        {
            if (!_sftp!.Exists(remoteRoot) || !_sftp.GetAttributes(remoteRoot).IsDirectory) return $"Error: directory not found in worker workspace: {path}";
            matches = EnumerateRemoteFiles(remoteRoot).Select(file => RelativeRemote(remoteRoot, file))
                .Where(relative => matcher.IsMatch(fullPath ? relative : BaseName(relative))).Take(301).ToArray();
        }
        return matches.Length == 0 ? $"No files matching \"{pattern}\" in worker workspace {Machine}." : string.Join('\n', matches.Take(300)) + (matches.Length > 300 ? "\n[showing first 300]" : string.Empty);
    }

    public string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase)
    {
        Regex expression;
        try { expression = new Regex(pattern, (ignoreCase == true ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)); }
        catch (ArgumentException exception) { return $"Error: invalid regular expression: {exception.Message}"; }
        string remoteRoot = ResolveRemotePath(path); Audit("search_files", $"/{pattern}/ {path}");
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
                    if (attributes.Size > 2 * 1024 * 1024) continue;
                    using var stream = _sftp.OpenRead(file);
                    using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
                    int lineNumber = 0;
                    while (reader.ReadLine() is { } line)
                    {
                        lineNumber++;
                        if (line.Contains('\0')) break;
                        if (!expression.IsMatch(line)) continue;
                        result.Add($"{RelativeRemote(remoteRoot, file)}:{lineNumber}: {line.Trim()}");
                        if (result.Count >= 100) break;
                    }
                }
                catch (RegexMatchTimeoutException) { return "Error: the pattern took too long to match."; }
                catch (Exception exception) when (exception is IOException or SftpException) { }
                if (result.Count >= 100) break;
            }
        }
        return result.Count == 0 ? $"No matches for /{pattern}/ in worker workspace {Machine}." : string.Join('\n', result) + (result.Count >= 100 ? "\n[stopped at 100 matches]" : string.Empty);
    }

    public string MoveFile(string source, string destination, bool? overwrite)
    {
        if (FrozenRefusal(covering: true, source, destination) is { } frozenRefusal) return frozenRefusal;
        string from = ResolveRemotePath(source), to = ResolveRemotePath(destination); Audit("move_file", $"{source} -> {destination}");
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

    public string DeleteFile(string path)
    {
        if (FrozenRefusal(covering: true, path) is { } frozenRefusal) return frozenRefusal;
        string remote = ResolveRemotePath(path); Audit("delete_file", path);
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

    public string ProjectOverview(string path, int? depth)
    {
        string root = ResolveRemotePath(path); Audit("project_overview", path);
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
