using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The fixed rules of the untouched-listed-files check (see StepAcceptance and EditCheckGate): which listed paths no change
/// touched, whether a report_blocker names a file the step left alone, and what the worker is told. Nothing here reads runner state.
/// </summary>
internal static class UntouchedFileRules
{
    /// <summary>
    /// The listed paths (full paths) that no change touched, that are not folders and that are not exempt. A listed file that
    /// does not exist and was not created counts as untouched too; the existing rule for files a step was meant to create
    /// usually fails the check first.
    /// </summary>
    internal static IReadOnlyList<string> UntouchedListed(IEnumerable<string> listed, ISet<string> changed, ISet<string> exempt) =>
        [.. listed.Where(path => !changed.Contains(path) && !exempt.Contains(path) && !Directory.Exists(path))];

    /// <summary>What the worker is told when a passing check is not taken as the step done yet, in its round or after it.</summary>
    internal static string Message(IReadOnlyList<string> files) =>
        $"The check passed, but these files listed for this step were not changed: {string.Join(", ", files)}. " +
        $"{EditNow(files)} If a file needs no change, call the report_blocker tool with that file's name and the reason as its evidence; saying so in your reply does not count.";

    /// <summary>The one-sentence action for untouched listed files: edit now, without reading other files first.</summary>
    internal static string EditNow(IReadOnlyList<string> files) => files.Count == 1
        ? $"The step lists {files[0]}, which this step has not changed yet. Edit {files[0]} now with edit_file or write_file to do what the step text asks for it; you do not need to read other files first."
        : $"The step lists {string.Join(", ", files)}, which this step has not changed yet. Edit each of them now with edit_file or write_file to do what the step text asks for it; you do not need to read other files first.";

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
