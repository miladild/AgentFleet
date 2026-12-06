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
    /// history, or it is made of call lines (a known tool name, its arguments in parentheses and nothing after them) with at most one
    /// other line, which comes first. A line of prose after a call, as in a numbered summary of finished work, is not such a reply.
    /// </summary>
    internal static bool Looks(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string trimmed = text.TrimStart();
        if (trimmed.StartsWith(CollapsedToolCalls.EarlierCallsSummary, StringComparison.Ordinal) ||
            trimmed.StartsWith("[earlier tool call", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // The rule: the call comes first or follows one sentence of prose, and every other line is a call too. A numbered summary
        // of work already done ("1. edit_file(a.ts): fixed the rounding") has prose after the call, so it is not a call line.
        string[] lines = trimmed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int prose = lines.Count(line => !CallLine().IsMatch(line));
        return lines.Any(line => CallLine().IsMatch(line)) && prose <= 1 && (CallLine().IsMatch(lines[0]) || CallLine().IsMatch(lines[1]));
    }

    [GeneratedRegex(@"^(?:\d+\.\s*)?(?:read_file|write_file|edit_file|list_directory|find_files|search_files|project_overview|move_file|delete_file|run_command|run_git_command|get_plan|search_context|report_blocker|dispute_test|web_search|web_fetch)\s*\((?:.*\)\s*[;.]?|[^)]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex CallLine();
}
