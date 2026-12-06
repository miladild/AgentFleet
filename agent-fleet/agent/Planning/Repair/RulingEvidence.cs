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

        string haystack = Normal(failureText);
        IReadOnlyList<string> named = NamedTests(paragraph);
        return named.Count == 0 || named.Any(name => haystack.Contains(Normal(name), StringComparison.OrdinalIgnoreCase));
    }

    // Backslashes read as slashes and a leading "./" is dropped, so a Windows path in the failure text matches the same path in the paragraph.
    private static string Normal(string text) => text.Replace('\\', '/').Replace("/./", "/").Replace("./", string.Empty, StringComparison.Ordinal);

    /// <summary>
    /// The tests a paragraph names: a file:line position inside a test file, a quoted identifier that has an underscore or a colon,
    /// and a quoted phrase right after the word "test". Ordinary quoted prose, a code identifier such as <c>cart.applyDiscount</c>
    /// and a position in a source file are not test names.
    /// </summary>
    /// <param name="paragraph">The paragraph the ruler wrote.</param>
    public static IReadOnlyList<string> NamedTests(string paragraph)
    {
        var names = new List<string>();
        names.AddRange(Position().Matches(paragraph).Select(match => match.Value).Where(value => TestPaths.IsTestPath(value[..value.LastIndexOf(':')])));
        names.AddRange(QuotedIdentifier().Matches(paragraph).Select(match => match.Groups["n"].Value));
        names.AddRange(AfterTestWord().Matches(paragraph).Select(match => match.Groups["n"].Value.Trim()));
        return [.. names.Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    [GeneratedRegex(@"[\w./\\-]+\.[A-Za-z]{1,5}:\d+", RegexOptions.CultureInvariant)]
    private static partial Regex Position();

    [GeneratedRegex(@"(?<=[\s:(,]|^)[`""'](?<n>(?=[\w.:]*[_:])[A-Za-z_][\w.:]{3,120})[`""'](?!\w)", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedIdentifier();

    // The opening quote follows a space, colon or bracket, so the apostrophe of "test's" does not open a quote, and the gap after "test" stops at a sentence end.
    [GeneratedRegex(@"\btests?\b[^\n""'`:;.]{0,20}?:?(?<=[\s:(])(?<q>[`""'])(?<n>[^\n""'`]{3,120})\k<q>(?!\w)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex AfterTestWord();
}
