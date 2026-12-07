namespace AgentFleet;

/// <summary>
/// Files that do not count as progress on a repair round: package-manager lock files, build caches and logs, and the files a
/// test run leaves behind. Each one changes on every build or test run, so a round that only touched them did not move the step.
/// </summary>
internal static partial class RepairLadder
{
    /// <summary>
    /// What a test run leaves behind: a file named with a generated id, a temporary file, or anything in a tmp or temp folder.
    /// Measured: rounds were classed as progress for 40 to 72 stray files a test wrote into the project while the failing test stayed
    /// the same. Only the progress count uses this: such a file is still a stray file for the leftover cleaner and the unlisted-file
    /// report, which must keep seeing it (<see cref="IncidentalFiles.IsIncidentalFile"/> is what those two share).
    /// </summary>
    public static bool IsTestRunLeftover(string path)
    {
        string[] parts = IncidentalFiles.PathParts(path);
        string name = parts[^1];
        return (IncidentalFiles.HasGeneratedId(name) && GeneratedIdDataExtensions.Contains(Path.GetExtension(name))) ||
               name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
               parts[..^1].Any(IncidentalFiles.IsScratchFolderName);
    }

    /// <summary>The extensions a file with a generated id in its name must have to count as a leftover; a source file such as data-1234567890.ts never does.</summary>
    private static readonly HashSet<string> GeneratedIdDataExtensions =
        new([".json", ".jsonl", ".ndjson", ".tmp", ".log", ".txt", ".db", ".sqlite", ".lock", ".csv", ""], StringComparer.OrdinalIgnoreCase);

    /// <summary>A changed file that is not progress on the step: an incidental file or what a test run left behind.</summary>
    public static bool IsNotProgress(string path) => IncidentalFiles.IsIncidentalFile(path) || IsTestRunLeftover(path);
}
