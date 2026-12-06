using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Files that do not count as progress on a repair round: package-manager lock files, build caches and logs, and the files a
/// test run leaves behind. Each one changes on every build or test run, so a round that only touched them did not move the step.
/// </summary>
internal static partial class RepairLadder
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
    /// What a test run leaves behind: a file named with a generated id, a temporary file, or anything in a tmp or temp folder.
    /// Measured: rounds were classed as progress for 40 to 72 stray files a test wrote into the project while the failing test stayed
    /// the same. Only the progress count uses this: such a file is still a stray file for the leftover cleaner and the unlisted-file
    /// report, which must keep seeing it (<see cref="IsIncidentalFile"/> is what those two share).
    /// </summary>
    public static bool IsTestRunLeftover(string path)
    {
        string[] parts = PathParts(path);
        string name = parts[^1];
        return (GeneratedId().IsMatch(name) && GeneratedIdDataExtensions.Contains(Path.GetExtension(name))) ||
               name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
               parts[..^1].Any(IsScratchFolderName);
    }

    /// <summary>The extensions a file with a generated id in its name must have to count as a leftover; a source file such as data-1234567890.ts never does.</summary>
    private static readonly HashSet<string> GeneratedIdDataExtensions =
        new([".json", ".jsonl", ".ndjson", ".tmp", ".log", ".txt", ".db", ".sqlite", ".lock", ".csv", ""], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A folder name that marks scratch space: named tmp or temp, or starting with .tmp or .temp (such as .tmp-alerts-tests). Only
    /// folders are judged by this, never a file name, and a name like tmpl or .tmpfile as a folder does not match unless it starts
    /// with the dotted prefix.
    /// </summary>
    private static bool IsScratchFolderName(string folder) =>
        folder.Equals("tmp", StringComparison.OrdinalIgnoreCase) || folder.Equals("temp", StringComparison.OrdinalIgnoreCase) ||
        folder.StartsWith(".tmp", StringComparison.OrdinalIgnoreCase) || folder.StartsWith(".temp", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file lives under a scratch folder (a tmp or temp folder, or one starting with .tmp or .temp) at any depth.</summary>
    public static bool IsInScratchFolder(string path) => PathParts(path)[..^1].Any(IsScratchFolderName);

    /// <summary>A changed file that is not progress on the step: an incidental file or what a test run left behind.</summary>
    public static bool IsNotProgress(string path) => IsIncidentalFile(path) || IsTestRunLeftover(path);

    private static string[] PathParts(string path) => path.Replace('\\', '/').Split('/');

    /// <summary>
    /// Whether a file name (not a path) carries a generated id: a GUID, a run of 32 hex digits, or a run of 10 or more digits (a
    /// timestamp). This is the one definition of a generated id, shared by the progress count and the scratch-file cleanup.
    /// </summary>
    public static bool HasGeneratedId(string fileName) => GeneratedId().IsMatch(fileName);

    [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}|[0-9a-f]{32}|[0-9]{10,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GeneratedId();
}
