using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds tests whose own comments say that the behaviour is not tested there: it "will be tested in integration tests", or the test
/// "for now" just checks something smaller. The tests are frozen after this step, so what they leave out is never checked.
/// </summary>
internal static partial class PostponedTests
{
    // Between two words: white space, and the marks of a comment that goes on over a line break.
    private const string Gap = @"[\s/*#]+";

    private const string Checks = "(?:verify|check|assert|test|confirm|ensure)";

    [GeneratedRegex(@"(?i)\b(?:will|should|must|has" + Gap + "to|needs" + Gap + "to|can" + Gap + "only)" + Gap + "be" + Gap +
        "(?:tested|covered|verified)" + Gap + @"(?:elsewhere\b|manually\b|(?:in|by|with|during)" + Gap + "(?:an?" + Gap + "|the" + Gap + ")?" +
        @"(?:(?:integration|end-to-end|e2e|manual|future)\b|(?:browser|system)" + Gap + @"test(?:s|ing)?\b)|in" + Gap + "(?:an?" + Gap + "|the" + Gap + @")?browser\b)" +
        @"|\bfor" + Gap + "now,?" + Gap + "(?:we" + Gap + "|let's" + Gap + ")?(?:just|only|simply)" + Gap + Checks + @"\b" +
        @"|\b(?:just|only|simply)" + Gap + Checks + @"\b[^.;]{0,80}?\bfor" + Gap + @"now\b")]
    private static partial Regex Postpones();

    [GeneratedRegex(@"(?<comment>//[^\r\n]*|/\*[\s\S]*?\*/)|'(?:[^'\\\r\n]|\\.)*'|""(?:[^""\\\r\n]|\\.)*""|`(?:[^`\\]|\\[\s\S])*`|\S")]
    private static partial Regex SlashCommentOrCode();

    [GeneratedRegex(@"(?<comment>#[^\r\n]*)|""""""[\s\S]*?""""""|'''[\s\S]*?'''|'(?:[^'\\\r\n]|\\.)*'|""(?:[^""\\\r\n]|\\.)*""|\S")]
    private static partial Regex HashCommentOrCode();

    [GeneratedRegex(@"\S")]
    private static partial Regex Visible();

    /// <summary>One line per comment that puts the behaviour off, with the comment's line.</summary>
    /// <param name="test">The test file.</param>
    internal static IReadOnlyList<string> Find(TestFileText test)
    {
        // Code and strings become semicolons, which no phrase can cross. Positions and line numbers stay the same.
        Regex parts = Path.GetExtension(test.Path).ToLowerInvariant() is ".py" or ".rb" ? HashCommentOrCode() : SlashCommentOrCode();
        string comments = parts.Replace(test.Text, part => part.Groups["comment"].Success ? part.Value : Visible().Replace(part.Value, ";"));
        string[] lines = test.Text.Split('\n');
        return [.. Postpones().Matches(comments)
            .Select(found => comments.AsSpan(0, found.Index).Count('\n'))
            .Distinct()
            .Select(line => $"{test.Path} line {line + 1}: {lines[line].Trim()}")];
    }

    /// <summary>What the model is told about the comments found.</summary>
    internal static string Feedback(IReadOnlyList<string> found) =>
        "These tests say themselves that they do not test the behaviour: " + string.Join("; ", found.Take(5)) + ". " +
        "The tests are frozen after this step, so what is left out here is never checked. Test what this step asks for now: run the code, " +
        "cause what the test is about and check the result. Removing the comment is not enough.";
}
