namespace AgentFleet;

/// <summary>
/// Direct, unsandboxed file access on the hub's own local filesystem. Unlike the sandbox, there is no container
/// boundary here and no path allowlist; the only limit is whatever the backend process's own OS-level permissions allow.
/// The tools themselves are the shared <see cref="FileTools"/>, the same ones a worker runs.
/// </summary>
internal static class HubFileSystemTools
{
    private static readonly FileTools Tools = new(new HubFileStorage());

    /// <summary>Dependency and build folders the file tools never descend into.</summary>
    internal static IReadOnlySet<string> SkippedFolderNames => WorkerPathRules.SkippedDirectories;

    /// <summary>A path as every hub tool reads it: absolute as given, relative to FLEET_FILES_ROOT or the working folder.</summary>
    internal static string Resolve(string path) => Path.GetFullPath(ResolvePath(path));

    /// <summary>A path as given, relative to FLEET_FILES_ROOT or the working folder, for a name that GetFullPath cannot resolve.</summary>
    internal static string ResolveAsGiven(string path) => ResolvePath(path);

    /// <summary>Reads a text file, or only the lines from startLine to endLine (see <see cref="FileTools.ReadFileAsync"/>).</summary>
    public static Task<string> ReadFileAsync(string path, int? startLine, int? endLine, CancellationToken cancellationToken) =>
        Tools.ReadFileAsync(path, startLine, endLine, cancellationToken);

    /// <summary>Writes a file, creating its folder when needed (see <see cref="FileTools.WriteFileAsync"/>).</summary>
    public static Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken) =>
        Tools.WriteFileAsync(path, content, cancellationToken);

    /// <summary>Replaces exact text in a file (see <see cref="FileTools.EditFileAsync"/>).</summary>
    public static Task<string> EditFileAsync(string path, string oldText, string newText, bool? replaceAll, CancellationToken cancellationToken) =>
        Tools.EditFileAsync(path, oldText, newText, replaceAll, cancellationToken);

    /// <summary>Lists a folder's entries, folders first (see <see cref="FileTools.ListDirectory"/>).</summary>
    public static string ListDirectory(string path) => Tools.ListDirectory(path);

    /// <summary>Finds files by glob (see <see cref="FileTools.FindFiles"/>).</summary>
    public static string FindFiles(string pattern, string? path) => Tools.FindFiles(pattern, path);

    /// <summary>Searches file contents with a regular expression (see <see cref="FileTools.SearchFiles"/>).</summary>
    public static string SearchFiles(string pattern, string? path, string? fileGlob, bool? ignoreCase) =>
        Tools.SearchFiles(pattern, path, fileGlob, ignoreCase);

    /// <summary>Shows a project folder at a glance (see <see cref="FileTools.ProjectOverview"/>).</summary>
    public static string ProjectOverview(string path, int? depth) => Tools.ProjectOverview(path, depth);

    /// <summary>Moves or renames a file or folder (see <see cref="FileTools.MoveFile"/>).</summary>
    public static string MoveFile(string source, string destination, bool? overwrite) => Tools.MoveFile(source, destination, overwrite);

    /// <summary>Deletes one file or an empty folder (see <see cref="FileTools.DeleteFile"/>).</summary>
    public static string DeleteFile(string path) => Tools.DeleteFile(path);

    // Relative paths resolve against the project folder of a plan session that reads on the hub (HubProjectFolderScope), else
    // FLEET_FILES_ROOT if set, otherwise the backend's own working directory - absolute paths are used exactly as given either way.
    private static string ResolvePath(string path)
    {
        if (Path.IsPathRooted(path))
        {
            return path;
        }

        string root = HubProjectFolderScope.Current ?? Environment.GetEnvironmentVariable("FLEET_FILES_ROOT") ?? Directory.GetCurrentDirectory();
        return Path.Combine(root, path);
    }
}
