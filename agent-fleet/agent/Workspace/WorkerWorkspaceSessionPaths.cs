using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Resolving paths on the worker, listing and transferring its files, and the small path and text helpers.
/// </summary>
internal sealed partial class WorkerWorkspaceSession
{
    private string ResolveRemotePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return RemoteRoot;
        string relative = WorkerWorkspacePath.RelativeToProject(path, _hubRoot, RemoteRoot);
        string resolved = JoinRemote(RemoteRoot, relative);
        try { EnsureNoLinkComponents(resolved); }
        catch (UnauthorizedAccessException exception) when (exception.Message != "Worker tool paths must be absolute on the remote machine.")
        {
            throw new WorkerPathRefusedException(exception.Message);
        }
        return resolved;
    }

    private string LocalRelativePath(string path)
    {
        try { return WorkerWorkspacePath.RelativeToProject(path, _hubRoot); }
        catch (WorkerPathRefusedException) { return string.Empty; }
    }

    private void EnsureNoLinkComponents(string path)
    {
        if (!path.StartsWith("/", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Worker tool paths must be absolute on the remote machine.");

        // File-access fakes represent a trusted in-memory workspace and have no link metadata.
        if (_fileAccess is not null) return;

        string[] paths = WorkerWorkspacePath.PathsForLinkCheck(path, _config.Platform);
        for (int i = 0; i < paths.Length; i++)
        {
            string current = paths[i];
            if (!_sftp!.Exists(current)) continue;
            var attributes = _sftp.GetAttributes(current);
            if (attributes.IsSymbolicLink || (i < paths.Length - 1 && !attributes.IsDirectory))
                throw new UnauthorizedAccessException("Worker tool path passes through a symbolic link or non-directory and was refused.");
        }
    }

    private string SafeHubPath(string relative)
    {
        string full = Path.GetFullPath(Path.Combine(_hubRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = _hubRoot.EndsWith(Path.DirectorySeparatorChar) ? _hubRoot : _hubRoot + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new IOException("Worker returned a path outside the project.");
        return full;
    }

    private IEnumerable<string> EnumerateStageFiles(string root)
    {
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.Count > 0)
        {
            string directory = pending.Pop();
            foreach (string subdirectory in Directory.EnumerateDirectories(directory))
            {
                var info = new DirectoryInfo(subdirectory);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || SkippedDirectories.Contains(info.Name)) continue;
                pending.Push(subdirectory);
            }
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                var info = new FileInfo(file);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || !AllowedRelative(Path.GetRelativePath(root, file).Replace('\\', '/'))) continue;
                yield return file;
            }
        }
    }

    private IEnumerable<string> EnumerateRemoteFiles(string directory)
    {
        foreach (var entry in _sftp!.ListDirectory(directory).Where(item => item.Name is not ("." or "..")))
        {
            if (entry.IsSymbolicLink) continue;
            if (entry.IsDirectory)
            {
                if (!SkippedDirectories.Contains(entry.Name))
                    foreach (string nested in EnumerateRemoteFiles(entry.FullName)) yield return nested;
            }
            else if (AllowedRelative(RelativeRemote(RemoteRoot, entry.FullName))) yield return entry.FullName;
        }
    }

    private IEnumerable<string> EnumerateRemoteFilesForRecovery(string directory, ICollection<string> linkConflicts)
    {
        foreach (var entry in _sftp!.ListDirectory(directory).Where(item => item.Name is not ("." or "..")))
        {
            if (entry.IsSymbolicLink)
            {
                string relative = RelativeRemote(RemoteRoot, entry.FullName);
                if (AllowedRelative(relative)) linkConflicts.Add(relative);
                continue;
            }

            if (entry.IsDirectory)
            {
                if (!SkippedDirectories.Contains(entry.Name))
                    foreach (string nested in EnumerateRemoteFilesForRecovery(entry.FullName, linkConflicts)) yield return nested;
            }
            else if (AllowedRelative(RelativeRemote(RemoteRoot, entry.FullName)))
            {
                yield return entry.FullName;
            }
        }
    }

    private void CreateDirectoryTree(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "/") return;
        EnsureNoLinkComponents(path);
        if (_sftp!.Exists(path)) return;
        string parent = Parent(path);
        if (parent != path && !_sftp.Exists(parent)) CreateDirectoryTree(parent);
        if (!_sftp.Exists(path)) _sftp.CreateDirectory(path);
    }

    private bool RemoteFileExists(string path) => _fileAccess?.Exists(path) ?? _sftp!.Exists(path);

    private async Task<string> ReadRemoteFileAsync(string path, CancellationToken cancellationToken)
    {
        if (_fileAccess is not null) return await _fileAccess.ReadTextAsync(path, cancellationToken);
        using var stream = _sftp!.OpenRead(path);
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    private async Task WriteRemoteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (_fileAccess is not null)
        {
            _fileAccess.CreateDirectoryTree(Parent(path));
            await _fileAccess.WriteTextAsync(path, content, cancellationToken);
            return;
        }

        CreateDirectoryTree(Parent(path));
        using var output = _sftp!.Open(path, FileMode.Create, FileAccess.Write);
        using var writer = new StreamWriter(output, new UTF8Encoding(false));
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
    }

    private void DeleteTree(string path)
    {
        if (_sftp is null || !_sftp.Exists(path)) return;
        var attributes = _sftp.GetAttributes(path);
        if (attributes.IsDirectory && !attributes.IsSymbolicLink)
        {
            foreach (var entry in _sftp.ListDirectory(path).Where(item => item.Name is not ("." or ".."))) DeleteTree(entry.FullName);
            _sftp.DeleteDirectory(path);
        }
        else _sftp.DeleteFile(path);
    }

    private void Audit(string tool) => _logger.LogInformation("Worker tool {Tool} invoked on {Machine}.", tool, Machine);

    private static string JoinRemote(params string[] parts)
    {
        string[] present = [.. parts.Where(part => !string.IsNullOrWhiteSpace(part))];
        if (present.Length == 0) return string.Empty;
        bool rooted = present[0].StartsWith("/", StringComparison.Ordinal);
        string joined = string.Join('/', present.Select(part => part.Trim('/')));
        return rooted ? "/" + joined : joined;
    }

    private static string Parent(string path) => path.LastIndexOf('/') is int index && index > 0 ? path[..index] : "/";

    private static string RelativeRemote(string root, string path) => path.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal) ? path[(root.TrimEnd('/').Length + 1)..] : string.Empty;

    private static string BaseName(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static string SafePart(string value) => Regex.Replace(value, "[^A-Za-z0-9_-]", "_");

    private static bool AllowedRelative(string relative) => !string.IsNullOrWhiteSpace(relative) &&
        !relative.Split('/').Any(SkippedDirectories.Contains) && !relative.Split('/').Any(PrivateDirectories.Contains) &&
        !relative.Split('/').Any(PrivateFiles.Contains) &&
        !relative.Split('/').Any(part => SecretEnvironmentFile.IsMatch(part) || PrivateExtensions.Contains(Path.GetExtension(part))) &&
        !relative.Split('/').Any(IsWindowsDeviceName) && !relative.Split('/').Any(IsNameTheHubCannotHold);

    // A Linux worker can hold a file whose name has a backslash or a colon (a test that built a Windows path writes one file in the
    // project root with the whole path as its name). A Windows hub cannot hold that name as a project path, so it is never synced
    // and never counts as unsynced work. Staging used to refuse it and park the step as an environment fault on every retry.
    private static bool IsNameTheHubCannotHold(string part) => OperatingSystem.IsWindows() && part.AsSpan().IndexOfAny('\\', ':') >= 0;

    // A Linux worker can create a file called nul (a command ending "> nul" does), but a Windows hub cannot hold one: its path
    // resolves to the nul device, outside the project, and the whole sync failed with "Worker returned a path outside the
    // project" (measured on a worker: the step was parked as an environment fault). Such a file stays on the worker and is not
    // synced; nothing on the hub can depend on a file it cannot have.
    private static bool IsWindowsDeviceName(string part) => OperatingSystem.IsWindows() && WindowsDeviceName.IsMatch(part.TrimEnd(' ', '.'));

    private static bool IsSafeRelative(string relative)
    {
        string normalized = relative.Replace('\\', '/');
        return AllowedRelative(normalized) && !Path.IsPathRooted(relative) &&
            !Regex.IsMatch(normalized, "^[A-Za-z]:") && !normalized.Contains('\0') &&
            !normalized.Split('/').Any(part => part is "" or "." or "..");
    }

    /// <summary>
    /// Tells whether a project-relative path is a file the sync and the tools may touch: not in a skipped or private folder, and not a private or secret file.
    /// </summary>
    internal static bool IsAllowedProjectFile(string relative) => AllowedRelative(relative);

    private static string HashFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Sha256Hex.Upper(stream);
    }

    private static string HashBytes(byte[] content) => Sha256Hex.Upper(content);

    private static string QuotePosix(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static string QuoteWindows(string value)
    {
        return "\"" + WindowsPath(value).Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static string WindowsPath(string value)
    {
        if (Regex.IsMatch(value, "^/[A-Za-z]:/")) value = value[1..];
        return value.Replace('/', '\\');
    }

    /// <summary>
    /// Builds the command that runs a shell command in a folder on a Windows worker. A command that chains steps with &amp;&amp; or || goes through cmd.exe, the rest through PowerShell.
    /// </summary>
    internal static string BuildWindowsCommand(string directory, string command)
    {
        if (!command.Contains("&&", StringComparison.Ordinal) && !command.Contains("||", StringComparison.Ordinal))
        {
            return BuildPowerShellCommand(directory, command);
        }

        string cmdCommand = $"cd /d {QuoteWindows(directory)} && {command}";
        return $"cmd.exe /d /s /c '{cmdCommand.Replace("'", "''", StringComparison.Ordinal)}'";
    }

    /// <summary>
    /// Builds the command that runs a PowerShell script in a folder on a Windows worker, always through PowerShell: for a script the
    /// fleet writes itself, where a quoted file name holding &amp;&amp; must not send it to cmd.exe.
    /// </summary>
    internal static string BuildPowerShellCommand(string directory, string script) =>
        $"Set-Location -LiteralPath {PowerShellLiteral(WindowsPath(directory))} -ErrorAction Stop; [Environment]::CurrentDirectory = (Get-Location).ProviderPath; {script}";

    private static string Truncate(string value) => TextClip.Cut(value, FileToolText.MaxReadCharacters, "\n[truncated at 50000 characters]");

    private static string NormalizeLines(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static int CountOccurrences(string text, string value)
    {
        int count = 0, index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0) { count++; index += value.Length; }
        return count;
    }

    private static Regex GlobRegex(string pattern)
    {
        string expression = "^" + Regex.Escape(pattern.Replace('\\', '/'))
            .Replace("\\*\\*", ".*").Replace("\\*", "[^/]*").Replace("\\?", ".") + "$";
        return new Regex(expression, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    }
}
