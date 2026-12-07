using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>The rules every place shares for a frozen test file: the refusal text and the project-relative comparison.</summary>
internal static class FrozenTestFiles
{
    /// <summary>The reply a file tool gives when it is asked to change a test file that an accepted tests step fixed for the plan.</summary>
    internal const string RefusalMessage = "This test file is fixed for this plan; change the code, not the test. If you believe the test is wrong, call dispute_test with the test and the reason.";

    /// <summary>The reply a file tool gives when a path names a file in the short (8.3) form Windows also accepts, which cannot be matched to a fixed test by name.</summary>
    internal const string ShortNameRefusal = "This path uses a short (8.3) file name, which cannot be checked against the fixed tests. Use the full file name instead.";

    // A Windows short name: up to eight characters, a tilde, a number and an optional short extension (LIMITT~1.CS).
    private static readonly Regex ShortName = new(@"^[^~]{1,8}~\d{1,6}(\.[^.~]{0,3})?$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The name a path is compared by. On Windows a name is the same name without a trailing dot or space, and a colon starts a
    /// stream name: "x.cs.", "x.cs::$DATA" and "x.cs:stream" all name "x.cs". Other platforms keep the name as it is.
    /// </summary>
    internal static string Canonical(string relative, bool windowsNames)
    {
        if (!windowsNames) return relative;
        return string.Join('/', relative.Split('/').Select(part =>
        {
            int colon = part.IndexOf(':');
            return (colon >= 0 ? part[..colon] : part).TrimEnd(' ', '.');
        }));
    }

    private static StringComparison Comparison(bool windowsNames) => windowsNames ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// The one rule for whether a project-relative path is a frozen file. Windows names are compared as Windows reads them (see Canonical).
    /// </summary>
    internal static bool Contains(IEnumerable<PlanFrozenTestFile> files, string relative, bool windowsNames)
    {
        string path = Canonical(relative, windowsNames);
        return files.Any(frozen => string.Equals(Canonical(frozen.Path, windowsNames), path, Comparison(windowsNames)));
    }

    /// <summary>
    /// Whether a path is a frozen file or a folder that holds one. A move or a delete of such a path would carry the file away or replace it.
    /// </summary>
    internal static bool Covers(IEnumerable<PlanFrozenTestFile> files, string relative, bool windowsNames)
    {
        string path = Canonical(relative, windowsNames);
        StringComparison comparison = Comparison(windowsNames);
        return files.Any(frozen =>
        {
            string frozenPath = Canonical(frozen.Path, windowsNames);
            return path.Length == 0 || string.Equals(frozenPath, path, comparison) || frozenPath.StartsWith(path + "/", comparison);
        });
    }

    /// <summary>
    /// Whether a path has a short (8.3) name part. A short name can name a frozen file without matching its full name, so on
    /// Windows such a path is refused while tests are frozen.
    /// </summary>
    internal static bool HasShortName(string relative) => relative.Split('/').Any(part => ShortName.IsMatch(part));

    /// <summary>
    /// The project-relative form of a path, or null when it is outside the project root (the caller then has no frozen file to match).
    /// </summary>
    internal static string? ProjectRelativeOrNull(string path, string root)
    {
        try
        {
            return WorkerWorkspacePath.RelativeToProject(path, root);
        }
        catch (WorkerPathRefusedException)
        {
            return null;
        }
    }
}

/// <summary>Raised when a frozen test file on the hub was changed and no verified accepted copy exists to put it back.</summary>
internal sealed class FrozenTestsUnrestorableException(string message) : Exception(message);
