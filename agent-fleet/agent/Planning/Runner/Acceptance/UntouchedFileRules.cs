using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The fixed rules of the untouched-listed-files check (see PlanRunner's untouched part): which listed paths no change touched,
/// and whether a report_blocker names a file the step left alone. Nothing here reads runner state.
/// </summary>
internal static class UntouchedFileRules
{
    /// <summary>
    /// The listed paths (full paths) that no change touched, that are not folders and that are not exempt. A listed file that
    /// does not exist and was not created counts as untouched too; the existing rule for files a step was meant to create
    /// usually fails the check first.
    /// </summary>
    internal static IReadOnlyList<string> UntouchedListed(IEnumerable<string> listed, ISet<string> changed, ISet<string> exempt) =>
        listed.Where(path => !changed.Contains(path) && !exempt.Contains(path) && !Directory.Exists(path)).ToArray();

    /// <summary>
    /// Whether the evidence text names the file, either by its project-relative path or by its bare file name, as a whole name
    /// (case ignored).
    /// </summary>
    internal static bool NamedIn(string evidence, string relative)
    {
        if (evidence.Length == 0)
        {
            return false;
        }

        foreach (string name in new[] { relative, Path.GetFileName(relative) })
        {
            if (Regex.IsMatch(evidence, @"(?<![\w.-])" + Regex.Escape(name) + @"(?![\w-])", RegexOptions.IgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
