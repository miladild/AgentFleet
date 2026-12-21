using System.Text;
using Renci.SshNet;
using static AgentFleet.WorkerPathRules;

namespace AgentFleet;

/// <summary>
/// Reaching files on the worker and on the hub: resolving and link-checking paths, listing, reading, writing, deleting and uploading.
/// A test supplies an in-memory file layer in place of the SFTP connection.
/// </summary>
internal sealed class WorkerRemoteFiles(WorkerConnection connection, string platform, string hubRoot, WorkerStagedState state,
    IWorkerWorkspaceFileAccess? fileAccess, string fleetFolder)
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

    /// <summary>
    /// Refuses a remote path that is not absolute or passes through a symbolic link or a file.
    /// <para>
    /// The SFTP library resolves a path on the server before it describes it, and the server's resolve follows links: asking for
    /// the attributes of a link to an existing folder describes the folder, so a link was never seen as one. A part is therefore
    /// also taken to be a link when the server resolves it to anything other than its parent's resolved path plus its own name.
    /// That is refused below the fleet's own folder on the worker (<c>&lt;root&gt;/agentfleet</c>), which only the fleet and the
    /// commands it runs write to. The fleet folder itself may be a link to another folder (a machine owner may point it at another
    /// disk), but it must resolve to a folder, not a file. A link above it (a home folder that is a link, say) is the machine
    /// owner's choice and is allowed, as before. Checked on a Linux and a Windows worker: real folders resolve to exactly the path asked for.
    /// </para>
    /// </summary>
    public void EnsureNoLinkComponents(string path)
    {
        if (!path.StartsWith("/", StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Worker tool paths must be absolute on the remote machine.");

        // File-access fakes represent a trusted in-memory workspace and have no link metadata.
        if (fileAccess is not null) return;

        RefuseLinks(WorkerWorkspacePath.PathsForLinkCheck(path, platform), Describe, _checkedFolders, new LinkRules(platform, fleetFolder));
    }

    /// <summary>What the server says about one path: the path it resolves to, and whether that is a link or a folder.</summary>
    internal readonly record struct RemoteEntry(string ResolvedPath, bool IsSymbolicLink, bool IsDirectory);

    /// <summary>
    /// The platform (for how names compare) and the fleet's folder on the worker. No part below the fleet's folder may be a link;
    /// the fleet's folder itself may be one, but must be a folder.
    /// </summary>
    internal readonly record struct LinkRules(string Platform, string FleetFolder)
    {
        /// <summary>How paths compare: without case on Windows, as its file system does.</summary>
        public StringComparison Comparison => string.Equals(Platform, "windows", StringComparison.OrdinalIgnoreCase)
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>True for the fleet's folder itself.</summary>
        public bool IsFleetFolder(string path) => string.Equals(path.TrimEnd('/'), FleetFolder.TrimEnd('/'), Comparison);

        /// <summary>True for anything below the fleet's folder; the folder itself is not below it.</summary>
        public bool IsBelowFleetFolder(string path) => path.StartsWith(FleetFolder.TrimEnd('/') + "/", Comparison);
    }

    /// <summary>
    /// Walks the parts of a path from the top (see <see cref="EnsureNoLinkComponents"/>). <paramref name="describe"/> returns
    /// null for a part that does not exist, which ends the walk: nothing below it exists either. <paramref name="checkedFolders"/>,
    /// when given, maps each folder already found to be a real folder to its resolved path; those are not asked about again.
    /// </summary>
    internal static void RefuseLinks(IReadOnlyList<string> parts, Func<string, RemoteEntry?> describe, Dictionary<string, string>? checkedFolders,
        LinkRules rules)
    {
        string? parentResolved = null;
        for (int i = 0; i < parts.Count; i++)
        {
            string current = parts[i];
            if (checkedFolders is not null && checkedFolders.TryGetValue(current, out string? known))
            {
                parentResolved = known;
                continue;
            }

            if (describe(current) is not { } entry) return;
            string expected = parentResolved is null ? current : parentResolved.TrimEnd('/') + "/" + current[(current.LastIndexOf('/') + 1)..];
            bool link = entry.IsSymbolicLink || !string.Equals(entry.ResolvedPath.TrimEnd('/'), expected.TrimEnd('/'), rules.Comparison);
            bool last = i == parts.Count - 1;
            // The fleet's folder may be a link (its target then carries on the walk), but it must be a folder.
            if ((link && rules.IsBelowFleetFolder(current)) || (!last && !entry.IsDirectory) || (rules.IsFleetFolder(current) && !entry.IsDirectory))
                throw new UnauthorizedAccessException("Worker tool path passes through a symbolic link or non-directory and was refused.");

            parentResolved = entry.ResolvedPath;
            if (entry.IsDirectory) checkedFolders?.TryAdd(current, entry.ResolvedPath);
        }
    }

    private RemoteEntry? Describe(string path)
    {
        try
        {
            Renci.SshNet.Sftp.ISftpFile file = Sftp.Get(path);
            return new RemoteEntry(file.FullName, file.IsSymbolicLink, file.IsDirectory);
        }
        catch (Renci.SshNet.Common.SftpPathNotFoundException)
        {
            return null;
        }
    }

    // Folders already found to be real folders, kept only while a bulk copy runs (see RememberCheckedFolders); null otherwise.
    private Dictionary<string, string>? _checkedFolders;

    /// <summary>
    /// While the returned scope is open, a folder found to be a real folder is not checked again. Used by the bulk copies (staging
    /// and refreshing from the hub), where nothing else runs on the worker, so a folder cannot become a link part way through;
    /// before, every folder of every file's path was checked again for each file. A tool call outside such a scope checks every part.
    /// </summary>
    public IDisposable RememberCheckedFolders()
    {
        Dictionary<string, string>? outer = _checkedFolders;
        _checkedFolders ??= new Dictionary<string, string>(
            string.Equals(platform, "windows", StringComparison.OrdinalIgnoreCase) ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        return new FolderScope(this, outer);
    }

    private sealed class FolderScope(WorkerRemoteFiles owner, Dictionary<string, string>? outer) : IDisposable
    {
        public void Dispose() => owner._checkedFolders = outer;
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

    /// <summary>
    /// Lists the allowed files below a folder on the worker, skipping links and skipped folders. <paramref name="sizes"/>, when
    /// given, receives each listed file's size as the listing reports it, so a caller need not ask the server about each file again.
    /// </summary>
    public IEnumerable<string> EnumerateRemoteFiles(string directory, IDictionary<string, long>? sizes = null, ICollection<string>? blockedFolders = null) =>
        WalkRemoteFiles(state.RemoteRoot, directory, ListServer, sizes, linkConflicts: null, NamesComparison, blocked: blockedFolders);

    /// <summary>Like <see cref="EnumerateRemoteFiles"/>, but reports each allowed link in <paramref name="linkConflicts"/> instead of skipping it silently.</summary>
    public IEnumerable<string> EnumerateRemoteFilesForRecovery(string directory, ICollection<string> linkConflicts) =>
        WalkRemoteFiles(state.RemoteRoot, directory, ListServer, sizes: null, linkConflicts, NamesComparison);

    /// <summary>How names compare on this worker: without case on Windows, as its file system does.</summary>
    private StringComparison NamesComparison => string.Equals(platform, "windows", StringComparison.OrdinalIgnoreCase)
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The canonical folder a listing came from: the parent of its entries' full names, or null when no entry says.</summary>
    internal static string? CanonicalFolder(IReadOnlyList<RemoteListingEntry> listing)
    {
        foreach (RemoteListingEntry entry in listing)
        {
            int index = entry.FullName.LastIndexOf('/');
            if (index > 0) return entry.FullName[..index];
        }
        return null;
    }

    /// <summary>One entry of a folder listing as the SFTP library reports it. FullName is the server's canonical path, which is the link target through a link.</summary>
    internal readonly record struct RemoteListingEntry(string Name, string FullName, bool IsDirectory, bool IsSymbolicLink, long Length);

    /// <summary>
    /// Records a link, or a folder that resolves elsewhere, that the walk skips. <paramref name="blocked"/> gets its relative path whatever its
    /// name, so a caller can keep what lies under it; <paramref name="linkConflicts"/> gets it only when a file may be listed under that name.
    /// </summary>
    private static void ReportSkipped(string remoteRoot, string path, ICollection<string>? linkConflicts, ICollection<string>? blocked)
    {
        if (linkConflicts is null && blocked is null) return;
        string relative = RequireRelative(remoteRoot, path);
        blocked?.Add(relative);
        if (linkConflicts is not null && AllowedRelative(relative)) linkConflicts.Add(relative);
    }

    private IEnumerable<RemoteListingEntry> ListServer(string directory) =>
        Sftp.ListDirectory(directory).Select(item => new RemoteListingEntry(item.Name, item.FullName, item.IsDirectory, item.IsSymbolicLink, item.Length));

    /// <summary>
    /// Walks the allowed files below <paramref name="directory"/>, skipping skipped folders. Every path is built from the folder asked for and
    /// the entry's name, never from the server's canonical full name (which, under a linked folder, is the link target and lies outside the
    /// asked path). A listed file that cannot be placed under <paramref name="remoteRoot"/> throws instead of being skipped. <paramref name="sizes"/>
    /// receives each file's size keyed by its built path; <paramref name="linkConflicts"/>, when given, receives each allowed link's relative path
    /// instead of skipping it silently.
    /// <para>
    /// The server flags a symbolic link, but a junction may come back unflagged with its listing canonicalised to the target. So each listing's
    /// canonical folder is taken from its entries' full names (their parent), and a child folder must resolve to its parent's canonical folder
    /// plus its name (compared without case on Windows). One that does not is treated like a link: its contents are skipped and, when
    /// <paramref name="linkConflicts"/> is given, it is reported. <paramref name="expectedResolved"/> is null for the root, whose canonical folder
    /// is whatever the server says. No extra server calls are made for this.
    /// </para>
    /// </summary>
    internal static IEnumerable<string> WalkRemoteFiles(string remoteRoot, string directory, Func<string, IEnumerable<RemoteListingEntry>> list,
        IDictionary<string, long>? sizes, ICollection<string>? linkConflicts, StringComparison comparison = StringComparison.Ordinal,
        string? expectedResolved = null, ICollection<string>? blocked = null)
    {
        RemoteListingEntry[] all = list(directory).ToArray();
        RemoteListingEntry[] listing = all.Where(item => item.Name is not ("." or "..")).ToArray();
        // An empty folder has only the "." entry to say where the listing came from.
        string? resolved = CanonicalFolder(listing) ??
            CanonicalFolder(all.Where(item => item.Name == "." && item.FullName.EndsWith("/.", StringComparison.Ordinal)).ToArray());
        if (expectedResolved is not null && resolved is not null && !string.Equals(resolved.TrimEnd('/'), expectedResolved.TrimEnd('/'), comparison))
        {
            ReportSkipped(remoteRoot, directory, linkConflicts, blocked);
            yield break;
        }

        foreach (RemoteListingEntry entry in listing)
        {
            string path = ChildPath(directory, entry.Name);
            if (entry.IsSymbolicLink)
            {
                ReportSkipped(remoteRoot, path, linkConflicts, blocked);
                continue;
            }

            if (entry.IsDirectory)
            {
                if (!SkippedDirectories.Contains(entry.Name))
                {
                    string? childExpected = resolved is null ? null : resolved.TrimEnd('/') + "/" + entry.Name;
                    foreach (string nested in WalkRemoteFiles(remoteRoot, path, list, sizes, linkConflicts, comparison, childExpected, blocked))
                        yield return nested;
                }
            }
            else if (AllowedRelative(RequireRelative(remoteRoot, path)))
            {
                if (sizes is not null) sizes[path] = entry.Length;
                yield return path;
            }
        }
    }

    /// <summary>Creates a folder and every missing folder above it on the worker.</summary>
    public void CreateDirectoryTree(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "/") return;
        EnsureNoLinkComponents(path);
        if (_checkedFolders?.ContainsKey(path) == true || Sftp.Exists(path)) return;
        string parent = Parent(path);
        if (parent != path && !Sftp.Exists(parent)) CreateDirectoryTree(parent);
        if (!Sftp.Exists(path)) Sftp.CreateDirectory(path);
    }

    /// <summary>Tells whether a path exists on the worker (or in the test file layer).</summary>
    public bool RemoteFileExists(string path) => fileAccess?.Exists(path) ?? Sftp.Exists(path);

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
            foreach (var entry in Sftp.ListDirectory(path).Where(item => item.Name is not ("." or ".."))) DeleteTree(ChildPath(path, entry.Name));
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
