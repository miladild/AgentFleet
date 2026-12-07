using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Resolving a plan step's declared files and patterns to paths in the project folder, and checking whether they exist.</summary>
internal static partial class FleetPlanContext
{
    /// <summary>
    /// The step's declared files as full paths inside the project folder (whether or not they exist yet).
    /// Anything outside the folder, or with an invalid path, is left out.
    /// </summary>
    public static IEnumerable<string> DeclaredPaths(PlanRecord plan, PlanStep step)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            yield break;
        }

        string root;
        try
        {
            root = Path.GetFullPath(plan.WorkingDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            yield break;
        }

        string prefix = root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (string requested in step.Files.Take(20))
        {
            string? path = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(requested) && requested.IndexOfAny(['\0', '\r', '\n']) < 0)
                {
                    path = Path.GetFullPath(Path.IsPathFullyQualified(requested) ? requested : Path.Combine(root, requested));
                }
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
            {
                path = null;
            }

            if (path is not null && path.StartsWith(prefix, comparison) && !LinkedPaths.HasLinkedPathComponent(root, path))
            {
                yield return path;
            }
        }
    }

    /// <summary>Whether the path holds a wildcard ("*" or "?"), so it names a set of files instead of one. See <see cref="DeclaredPathMatch.IsPattern"/>.</summary>
    public static bool IsPattern(string path) => DeclaredPathMatch.IsPattern(path);

    /// <summary>Whether a declared path is there: a file, a folder, or for a pattern, at least one file it matches.</summary>
    public static bool DeclaredExists(string declared) =>
        IsPattern(declared) ? PatternFiles(declared).Any() : File.Exists(declared) || Directory.Exists(declared);

    /// <summary>Whether a declared path names this file: the file itself, a folder it is in, or a pattern it matches. See <see cref="DeclaredPathMatch.Names"/>.</summary>
    public static bool Names(string declared, string path) => DeclaredPathMatch.Names(declared, path);

    /// <summary>The files a pattern matches, looked for under the folder before its first wildcard.</summary>
    public static IEnumerable<string> PatternFiles(string pattern)
    {
        int wildcard = pattern.IndexOfAny(['*', '?']);
        int cut = pattern.LastIndexOfAny(['\\', '/'], Math.Max(0, wildcard));
        if (cut <= 0)
        {
            return [];
        }

        Regex regex = DeclaredPathMatch.PatternRegex(pattern);
        return SnapshotFiles(pattern[..cut]).Where(file => regex.IsMatch(file.Replace('\\', '/'))).Order(StringComparer.OrdinalIgnoreCase);
    }
}
