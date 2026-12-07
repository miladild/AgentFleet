using System.Text;
using Renci.SshNet;
using static AgentFleet.WorkerPathRules;

namespace AgentFleet;

/// <summary>
/// Reaching files on the worker and on the hub: resolving and link-checking paths, listing, reading, writing, deleting and uploading.
/// A test supplies an in-memory file layer in place of the SFTP connection.
/// </summary>
internal sealed class WorkerRemoteFiles(WorkerConnection connection, string platform, string hubRoot, WorkerStagedState state,
    IWorkerWorkspaceFileAccess? fileAccess)
{
    /// <summary>
    /// How long to wait before each new attempt to open a hub file for upload. Measured: a file that existed before and after was
    /// reported as not found for under a second right after the worker's changes were written back to the hub, and the step was parked.
    /// </summary>
    private static readonly TimeSpan[] HubFileOpenPauses = [TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    private SftpClient Sftp => connection.Sftp!;

    /// <summary>The file layer a test supplied in place of the SFTP connection, or null.</summary>
    public IWorkerWorkspaceFileAccess? InMemoryLayer => fileAccess;

    /// <summary>Turns a tool path into a path inside the staged project on the worker; no part of it may be a link.</summary>
    public string ResolveRemotePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return state.RemoteRoot;
        string relative = WorkerWorkspacePath.RelativeToProject(path, hubRoot, state.RemoteRoot);
        string resolved = JoinRemote(state.RemoteRoot, relative);
        try { EnsureNoLinkComponents(resolved); }
        catch (UnauthorizedAccessException exception) when (exception.Message != "Worker tool paths must be absolute on the remote machine.")
        {
            throw new WorkerPathRefusedException(exception.Message);
        }
        return resolved;
    }

    /// <summary>The project-relative form of a hub-side path, or empty when it is outside the project.</summary>
    public string LocalRelativePath(string path)
    {
        try { return WorkerWorkspacePath.RelativeToProject(path, hubRoot); }
        catch (WorkerPathRefusedException) { return string.Empty; }
    }

    /// <summary>Refuses a remote path that is not absolute or passes through a symbolic link or a file.</summary>
    public void EnsureNoLinkComponents(string path)
    {
        if (!path.StartsWith("/", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Worker tool paths must be absolute on the remote machine.");

        // File-access fakes represent a trusted in-memory workspace and have no link metadata.
        if (fileAccess is not null) return;

        string[] paths = WorkerWorkspacePath.PathsForLinkCheck(path, platform);
        for (int i = 0; i < paths.Length; i++)
        {
            string current = paths[i];
            if (!Sftp.Exists(current)) continue;
            var attributes = Sftp.GetAttributes(current);
            if (attributes.IsSymbolicLink || (i < paths.Length - 1 && !attributes.IsDirectory))
                throw new UnauthorizedAccessException("Worker tool path passes through a symbolic link or non-directory and was refused.");
        }
    }

    /// <summary>The full hub path of a project-relative path; one that leaves the project is refused.</summary>
    public string SafeHubPath(string relative)
    {
        string full = Path.GetFullPath(Path.Combine(hubRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = hubRoot.EndsWith(Path.DirectorySeparatorChar) ? hubRoot : hubRoot + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, PathComparison.Comparison))
            throw new IOException("Worker returned a path outside the project.");
        return full;
    }

    /// <summary>Lists the hub files that may be staged: no links, no skipped folders, no private files.</summary>
    public IEnumerable<string> EnumerateStageFiles(string root)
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

    /// <summary>Lists the allowed files below a folder on the worker, skipping links and skipped folders.</summary>
    public IEnumerable<string> EnumerateRemoteFiles(string directory)
    {
        foreach (var entry in Sftp.ListDirectory(directory).Where(item => item.Name is not ("." or "..")))
        {
            if (entry.IsSymbolicLink) continue;
            if (entry.IsDirectory)
            {
                if (!SkippedDirectories.Contains(entry.Name))
                    foreach (string nested in EnumerateRemoteFiles(entry.FullName)) yield return nested;
            }
            else if (AllowedRelative(RelativeRemote(state.RemoteRoot, entry.FullName))) yield return entry.FullName;
        }
    }

    /// <summary>Like <see cref="EnumerateRemoteFiles"/>, but reports each allowed link in <paramref name="linkConflicts"/> instead of skipping it silently.</summary>
    public IEnumerable<string> EnumerateRemoteFilesForRecovery(string directory, ICollection<string> linkConflicts)
    {
        foreach (var entry in Sftp.ListDirectory(directory).Where(item => item.Name is not ("." or "..")))
        {
            if (entry.IsSymbolicLink)
            {
                string relative = RelativeRemote(state.RemoteRoot, entry.FullName);
                if (AllowedRelative(relative)) linkConflicts.Add(relative);
                continue;
            }

            if (entry.IsDirectory)
            {
                if (!SkippedDirectories.Contains(entry.Name))
                    foreach (string nested in EnumerateRemoteFilesForRecovery(entry.FullName, linkConflicts)) yield return nested;
            }
            else if (AllowedRelative(RelativeRemote(state.RemoteRoot, entry.FullName)))
            {
                yield return entry.FullName;
            }
        }
    }

    /// <summary>Creates a folder and every missing folder above it on the worker.</summary>
    public void CreateDirectoryTree(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "/") return;
        EnsureNoLinkComponents(path);
        if (Sftp.Exists(path)) return;
        string parent = Parent(path);
        if (parent != path && !Sftp.Exists(parent)) CreateDirectoryTree(parent);
        if (!Sftp.Exists(path)) Sftp.CreateDirectory(path);
    }

    /// <summary>Tells whether a path exists on the worker (or in the test file layer).</summary>
    public bool RemoteFileExists(string path) => fileAccess?.Exists(path) ?? Sftp.Exists(path);

    /// <summary>Reads a worker file as text.</summary>
    public async Task<string> ReadRemoteFileAsync(string path, CancellationToken cancellationToken)
    {
        if (fileAccess is not null) return await fileAccess.ReadTextAsync(path, cancellationToken);
        using var stream = Sftp.OpenRead(path);
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(cancellationToken);
    }

    /// <summary>Writes a worker file as UTF-8 text without a byte order mark, creating its folders first.</summary>
    public async Task WriteRemoteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (fileAccess is not null)
        {
            fileAccess.CreateDirectoryTree(Parent(path));
            await fileAccess.WriteTextAsync(path, content, cancellationToken);
            return;
        }

        CreateDirectoryTree(Parent(path));
        using var output = Sftp.Open(path, FileMode.Create, FileAccess.Write);
        using var writer = new StreamWriter(output, new UTF8Encoding(false));
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
    }

    /// <summary>Reads a worker file's exact bytes, or null when it does not exist.</summary>
    public async Task<byte[]?> ReadRemoteBytesAsync(string path, CancellationToken cancellationToken)
    {
        if (!RemoteFileExists(path)) return null;
        if (fileAccess is not null) return Encoding.UTF8.GetBytes(await fileAccess.ReadTextAsync(path, cancellationToken));

        using var content = new MemoryStream();
        Sftp.DownloadFile(path, content);
        return content.ToArray();
    }

    /// <summary>Writes a worker file's exact bytes, creating its folders first.</summary>
    public async Task WriteRemoteBytesAsync(string remote, byte[] contents, CancellationToken cancellationToken)
    {
        if (fileAccess is not null)
        {
            fileAccess.CreateDirectoryTree(Parent(remote));
            await fileAccess.WriteTextAsync(remote, Encoding.UTF8.GetString(contents), cancellationToken);
            return;
        }

        CreateDirectoryTree(Parent(remote));
        using var output = Sftp.Open(remote, FileMode.Create, FileAccess.Write);
        await output.WriteAsync(contents, cancellationToken);
    }

    /// <summary>Deletes a worker file if it exists; the in-memory test layer cannot delete.</summary>
    public void DeleteRemoteFile(string remote)
    {
        if (!RemoteFileExists(remote)) return;
        if (fileAccess is not null) throw new NotSupportedException("The in-memory file layer cannot delete a file.");
        Sftp.DeleteFile(remote);
    }

    /// <summary>Deletes a file, or a folder with everything in it.</summary>
    public void DeleteTree(string path)
    {
        if (connection.Sftp is null || !Sftp.Exists(path)) return;
        var attributes = Sftp.GetAttributes(path);
        if (attributes.IsDirectory && !attributes.IsSymbolicLink)
        {
            foreach (var entry in Sftp.ListDirectory(path).Where(item => item.Name is not ("." or ".."))) DeleteTree(entry.FullName);
            Sftp.DeleteDirectory(path);
        }
        else Sftp.DeleteFile(path);
    }

    /// <summary>Uploads one hub file. On a Linux worker a script that is meant to be run keeps the right to run (see <see cref="UploadKeepingMode"/>).</summary>
    public void UploadHubFile(string source, string destination) =>
        UploadKeepingMode(new HubFileUpload(source, destination), string.Equals(platform, "linux", StringComparison.OrdinalIgnoreCase),
            (stream, path) => Sftp.UploadFile(stream, path, canOverride: true),
            (path, mode) => Sftp.ChangePermissions(path, mode));

    /// <summary>
    /// Uploads a file and, for a Linux worker, makes it executable when it was meant to be: an upload gives a new file the default
    /// mode, so a project's own script (`./gradlew`, `scripts/check.sh`) would fail with "Permission denied" on the worker. On a
    /// Windows hub there is no mode to copy, so a file that starts with `#!` is taken to be a script; on a Unix hub the file's own
    /// execute bit decides. Other files are left as the upload made them, and nothing is changed for a Windows worker.
    /// </summary>
    internal static void UploadKeepingMode(HubFileUpload file, bool linuxWorker, Action<Stream, string> upload, Action<string, short> setMode,
        HubFileOpenRetry? openRetry = null)
    {
        HubFileOpenRetry retry = openRetry ?? new(HubFileOpenPauses, Thread.Sleep);
        using FileStream input = OpenHubFile(file.Source, retry.Pauses, retry.Sleep);
        bool executable = linuxWorker && IsMeantToBeExecuted(input, file.Source);
        input.Position = 0;
        upload(input, file.Destination);
        if (executable)
        {
            setMode(file.Destination, 755);
        }
    }

    /// <summary>
    /// Opens a hub file for reading. A file error (not found, in use) is tried again after each pause; any other error, and the
    /// error from the last attempt, is thrown.
    /// </summary>
    internal static FileStream OpenHubFile(string source, IReadOnlyList<TimeSpan> pauses, Action<TimeSpan> sleep)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return File.OpenRead(source);
            }
            catch (IOException) when (attempt < pauses.Count)
            {
                sleep(pauses[attempt]);
            }
        }
    }

    /// <summary>Reports whether a hub file is meant to be run: on a Unix hub its execute bit decides, on a Windows hub a leading #! line does.</summary>
    internal static bool IsMeantToBeExecuted(FileStream input, string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;
        }

        return input.ReadByte() == '#' && input.ReadByte() == '!';
    }
}
