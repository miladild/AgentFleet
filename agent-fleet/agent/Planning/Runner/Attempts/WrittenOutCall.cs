using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Spots a reply that holds a tool call written out as plain text instead of made through the tool interface: a small model
/// sometimes answers with a call written as prose, or continues the shortened-history note it was shown. Such a reply made no
/// call, so the round would count as a stall for text the model never meant as an answer.
/// </summary>
internal static partial class WrittenOutCall
{
    /// <summary>The one-line instruction a model gets when its reply wrote a call out as text.</summary>
    internal const string Reask = "Your last reply wrote a tool call out as text, so nothing ran. Make the call through the tool interface instead of writing it as text.";

    /// <summary>
    /// Whether a reply that made no tool call is a call written out as text: it starts with the earlier-calls note of the shortened
    /// history, or one of its lines starts with a known tool name followed by an opening parenthesis.
    /// </summary>
    internal static bool Looks(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.TrimStart();
        return trimmed.StartsWith(CollapsedToolCalls.EarlierCallsSummary, StringComparison.Ordinal) ||
               trimmed.StartsWith("[earlier tool call", StringComparison.OrdinalIgnoreCase) ||
               CallLine().IsMatch(text);
    }

    [GeneratedRegex(@"^\s*(?:\d+\.\s*)?(?:read_file|write_file|edit_file|list_directory|find_files|search_files|project_overview|move_file|delete_file|run_command|run_git_command|get_plan|search_context|report_blocker|dispute_test|web_search|web_fetch)\s*\(", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CallLine();
}
