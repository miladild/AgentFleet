namespace AgentFleet;

/// <summary>
/// Direct, unsandboxed file access on the hub's own local filesystem - unlike
/// DockerSandboxExecutor, there is no container boundary here. Deliberately
/// unrestricted (no path allowlist) per explicit user choice; the only limit is
/// whatever the backend process's own OS-level permissions allow.
/// </summary>
internal static partial class HubFileSystemTools
{
    private const int MaxReadCharacters = 50_000;
    private const int MaxSearchMatches = 100;
    private const int MaxFoundPaths = 300;
    private const int MaxSearchLineLength = 240;
    private const long MaxSearchFileBytes = 2 * 1024 * 1024;

    // Directories nobody wants search results from: dependency and build output.
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".next", "dist", "build", "out", ".venv", "venv",
        "__pycache__", ".idea", ".vs", "target", "coverage"
    };

    /// <summary>Dependency and build folders the file tools never descend into.</summary>
    internal static IReadOnlySet<string> SkippedFolderNames => SkippedDirectories;

    /// <summary>A path as every hub tool reads it: absolute as given, relative to FLEET_FILES_ROOT or the working folder.</summary>
    internal static string Resolve(string path) => Path.GetFullPath(ResolvePath(path));

    /// <summary>A path as given, relative to FLEET_FILES_ROOT or the working folder, for a name that GetFullPath cannot resolve.</summary>
    internal static string ResolveAsGiven(string path) => ResolvePath(path);

    public static async Task<string> ReadFileAsync(
        string path,
        int? startLine,
        int? endLine,
        CancellationToken cancellationToken)
    {
        string resolved = ResolvePath(path);
        if (!File.Exists(resolved))
        {
            return $"Error: file not found: {resolved}";
        }

        string content = await File.ReadAllTextAsync(resolved, cancellationToken);

        if (startLine is not null || endLine is not null)
        {
            string[] lines = content.Split('\n');
            int first = Math.Max(startLine ?? 1, 1);
            int last = Math.Min(endLine ?? lines.Length, lines.Length);
            if (first > lines.Length)
            {
                return $"Error: startLine {first} is past the end of the file ({lines.Length} lines).";
            }

            if (last < first)
            {
                return $"Error: endLine {last} is before startLine {first}.";
            }

            string slice = string.Join("\n", lines[(first - 1)..last]).TrimEnd('\r');
            string header = $"[lines {first}-{last} of {lines.Length}]\n";
            return Truncate(header + slice, resolved, content.Length);
        }

        return Truncate(content, resolved, content.Length);
    }

    public static async Task<string> WriteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        if (HubFrozenTestScope.Current?.Refusal(path) is { } frozenRefusal) return frozenRefusal;
        string resolved = ResolvePath(path);
        if (File.Exists(resolved) && await File.ReadAllTextAsync(resolved, cancellationToken) == content)
        {
            return $"Unchanged: {path} already has exactly this content; nothing was written. Run the tests with run_command to see what actually fails.";
        }

        string? directory = Path.GetDirectoryName(resolved);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllTextAsync(resolved, content, cancellationToken);
        return $"Wrote {content.Length} characters to {resolved}";
    }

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

    private static string Truncate(string content, string resolved, int totalCharacters)
    {
        if (content.Length <= MaxReadCharacters)
        {
            return content;
        }

        return content[..MaxReadCharacters] +
            $"\n\n[truncated: {resolved} is {totalCharacters} characters, showing the first {MaxReadCharacters}. " +
            "Use startLine and endLine to read the rest.]";
    }
}
