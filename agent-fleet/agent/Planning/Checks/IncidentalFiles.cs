using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Which files a build, a package manager or a test run leaves behind on its own: lock files, build caches, logs, scratch folders
/// and files named with a generated id. The leftover cleaner, the unlisted-file report and the repair ladder's progress count all
/// ask here, so each one reads the same definition.
/// </summary>
internal static partial class IncidentalFiles
{
    /// <summary>
    /// A file that a package manager or a build rewrites as a side effect, which is not a change to the code the failing check
    /// is about: lock files, build caches and logs. A round that changed only these made no progress on the step, unless the
    /// step names the file.
    /// </summary>
    public static bool IsIncidentalFile(string path)
    {
        string name = PathParts(path)[^1];
        return name.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".tsbuildinfo", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("package-lock.json", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("npm-shrinkwrap.json", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("packages.lock.json", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("pnpm-lock.yaml", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("bun.lockb", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("go.sum", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("poetry.lock", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A folder name that marks scratch space: named tmp or temp, or starting with .tmp or .temp (such as .tmp-alerts-tests). Only
    /// folders are judged by this, never a file name, and a name like tmpl or .tmpfile as a folder does not match unless it starts
    /// with the dotted prefix.
    /// </summary>
    internal static bool IsScratchFolderName(string folder) =>
        folder.Equals("tmp", StringComparison.OrdinalIgnoreCase) || folder.Equals("temp", StringComparison.OrdinalIgnoreCase) ||
        folder.StartsWith(".tmp", StringComparison.OrdinalIgnoreCase) || folder.StartsWith(".temp", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file lives under a scratch folder (a tmp or temp folder, or one starting with .tmp or .temp) at any depth.</summary>
    public static bool IsInScratchFolder(string path) => PathParts(path)[..^1].Any(IsScratchFolderName);

    /// <summary>The parts of a path, split at either kind of slash.</summary>
    internal static string[] PathParts(string path) => path.Replace('\\', '/').Split('/');

    /// <summary>
    /// Whether a file name (not a path) carries a generated id: a GUID, a run of 32 hex digits, or a run of 10 or more digits (a
    /// timestamp). This is the one definition of a generated id, shared by the progress count and the scratch-file cleanup.
    /// </summary>
    public static bool HasGeneratedId(string fileName) => GeneratedId().IsMatch(fileName);

    [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|[0-9a-f]{32}|[0-9]{10,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GeneratedId();
}
