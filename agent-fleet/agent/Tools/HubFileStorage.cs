namespace AgentFleet;

/// <summary>
/// The hub's own disk as the file tools reach it: direct, unsandboxed access. Unlike the sandbox, there is no container boundary
/// here and no path allowlist; the only limit is whatever the backend process's own OS-level permissions allow. Paths resolve as
/// <see cref="ResolveAsGiven"/> says, a reply names the path it resolved, and a frozen test file of a plan that runs on the hub is
/// refused.
/// </summary>
internal sealed class HubFileStorage : IFileToolStorage
{
    private static readonly IDisposable Nothing = new NothingHeld();

    /// <summary>A path as every hub tool reads it: absolute as given, relative to FLEET_FILES_ROOT or the working folder.</summary>
    internal static string ResolveFull(string path) => Path.GetFullPath(ResolveAsGiven(path));

    /// <summary>
    /// A path as given, for a name that GetFullPath cannot resolve. Relative paths resolve against the project folder of a plan
    /// session that reads on the hub (HubProjectFolderScope), else FLEET_FILES_ROOT if set, otherwise the backend's own working
    /// directory; absolute paths are used exactly as given either way.
    /// </summary>
    internal static string ResolveAsGiven(string path)
    {
        if (Path.IsPathRooted(path))
        {
            return path;
        }

        string root = HubProjectFolderScope.Current ?? Environment.GetEnvironmentVariable("FLEET_FILES_ROOT") ?? Directory.GetCurrentDirectory();
        return Path.Combine(root, path);
    }

    /// <inheritdoc />
    public string Place => string.Empty;

    /// <summary>Windows and macOS file systems ignore case by default; Linux ones keep it.</summary>
    public bool NamesIgnoreCase => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    /// <inheritdoc />
    public string Resolve(string? path) => ResolveAsGiven(string.IsNullOrWhiteSpace(path) ? "." : path);

    /// <summary>
    /// The resolved path with one kind of separator, so "src/a.js" under a Windows root reads as one path rather than a mix.
    /// Only the shown text changes: names are kept exactly (no trimming as a full-path lookup would do), and a backslash is a
    /// separator only where the machine treats it as one.
    /// </summary>
    public string Show(string? given, string resolved) =>
        Path.AltDirectorySeparatorChar == Path.DirectorySeparatorChar
            ? resolved
            : resolved.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

    /// <inheritdoc />
    public string? RefuseChange(string path) => HubFrozenTestScope.Current?.Refusal(path);

    /// <inheritdoc />
    public string? RefuseRemoval(string path) => HubFrozenTestScope.Current?.CoveringRefusal(path);

    /// <inheritdoc />
    public void Audit(string tool)
    {
    }

    /// <inheritdoc />
    public Task<IDisposable> EnterAsync(CancellationToken cancellationToken) => Task.FromResult(Nothing);

    /// <inheritdoc />
    public IDisposable Enter() => Nothing;

    /// <inheritdoc />
    public bool FileExists(string resolved) => File.Exists(resolved);

    /// <inheritdoc />
    public bool DirectoryExists(string resolved) => Directory.Exists(resolved);

    /// <inheritdoc />
    public async Task<byte[]?> ReadBytesAsync(string resolved, CancellationToken cancellationToken) =>
        File.Exists(resolved) ? await File.ReadAllBytesAsync(resolved, cancellationToken) : null;

    /// <inheritdoc />
    public Task WriteBytesAsync(string resolved, byte[] contents, CancellationToken cancellationToken)
    {
        if (Path.GetDirectoryName(resolved) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        return File.WriteAllBytesAsync(resolved, contents, cancellationToken);
    }

    /// <inheritdoc />
    public void Move(string from, string to, bool replaceFile)
    {
        if (Path.GetDirectoryName(to) is { Length: > 0 } directory)
        {
            Directory.CreateDirectory(directory);
        }

        if (File.Exists(from))
        {
            File.Move(from, to, replaceFile);
        }
        else
        {
            Directory.Move(from, to);
        }
    }

    /// <inheritdoc />
    public void Delete(string resolved, bool isDirectory)
    {
        if (isDirectory)
        {
            Directory.Delete(resolved, recursive: false);
        }
        else
        {
            File.Delete(resolved);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<FileToolEntry>? List(string directory)
    {
        try
        {
            return
            [
                .. new DirectoryInfo(directory).EnumerateFileSystemInfos().Select(entry => new FileToolEntry(
                    entry.Name, entry.FullName, entry is DirectoryInfo, (entry.Attributes & FileAttributes.ReparsePoint) != 0)),
            ];
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return null;
        }
    }

    /// <inheritdoc />
    public byte[]? ReadSmallFile(string file, long maxBytes)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length > maxBytes)
            {
                return null;
            }

            using var content = new MemoryStream((int)stream.Length);
            stream.CopyTo(content);
            return content.ToArray();
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return null;
        }
    }

    /// <inheritdoc />
    public string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    /// <summary>
    /// Tells whether a file found while walking below <paramref name="root"/> may be listed and searched. Inside the project folder
    /// of a plan session or plan step on the hub the path is judged from the project folder, as a worker judges it, so a walk that starts inside
    /// <c>.git</c>, <c>node_modules</c> or <c>.ssh</c> still shows nothing of them. Without a project folder (chat with full paths)
    /// or for a file outside it, the path is judged from the folder the walk started in.
    /// </summary>
    public bool IsVisible(string root, string file) => WorkerPathRules.AllowedRelative(Relative(VisibilityRoot(file) ?? root, file));

    // The project folder in scope when the file lies inside it, otherwise null.
    private static string? VisibilityRoot(string file)
    {
        string? project = HubProjectFolderScope.Current ?? HubFrozenTestScope.Current?.Root ?? HubVisibilityScope.Current;
        if (project is null)
        {
            return null;
        }

        string relative = Path.GetRelativePath(project, file);
        bool inside = !Path.IsPathRooted(relative) && relative != "." &&
            !relative.Replace('\\', '/').Split('/').Any(part => part == "..");
        return inside ? project : null;
    }

    private sealed class NothingHeld : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
