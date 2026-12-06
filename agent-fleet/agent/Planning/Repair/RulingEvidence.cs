using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Checks a ruler's code-wrong paragraph against the failure text the check printed, before the paragraph is handed to the step's
/// worker. A paragraph that names tests which the check never reported would send the worker after the wrong thing.
/// </summary>
internal static partial class RulingEvidence
{
    /// <summary>
    /// Whether the paragraph may be forwarded. A paragraph that names no test passes unchanged. One that names tests passes when at least
    /// one of them (a test name or a file:line position) appears in the failure text, compared without regard to case. One that names
    /// tests and none of them appears there does not pass.
    /// </summary>
    /// <param name="paragraph">The paragraph the ruler wrote.</param>
    /// <param name="failureText">What the check printed. Empty or null means there is nothing to compare with, and the paragraph passes.</param>
    public static bool Supports(string? paragraph, string? failureText)
    {
        if (string.IsNullOrWhiteSpace(paragraph) || string.IsNullOrWhiteSpace(failureText))
        {
            return true;
        }

        IReadOnlyList<string> named = NamedTests(paragraph);
        return named.Count == 0 || named.Any(name => failureText.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The tests a paragraph names: a file:line position, a quoted identifier that is qualified or has an underscore, and a quoted
    /// phrase right after the word "test". Ordinary quoted prose is not a test name.
    /// </summary>
    /// <param name="paragraph">The paragraph the ruler wrote.</param>
    public static IReadOnlyList<string> NamedTests(string paragraph)
    {
        var names = new List<string>();
        names.AddRange(Position().Matches(paragraph).Select(match => match.Value));
        names.AddRange(QuotedIdentifier().Matches(paragraph).Select(match => match.Groups["n"].Value));
        names.AddRange(AfterTestWord().Matches(paragraph).Select(match => match.Groups["n"].Value.Trim()));
        return [.. names.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    [GeneratedRegex(@"[\w./\\-]+\.[A-Za-z]{1,5}:\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Position();

    [GeneratedRegex(@"[`""'](?<n>(?=[\w.:]*[_.:])[A-Za-z_][\w.:]{3,120})[`""']", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedIdentifier();

    [GeneratedRegex(@"\btests?\b[^\n""'`]{0,20}?(?<q>[`""'])(?<n>[^\n""'`]{3,120})\k<q>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AfterTestWord();
}
