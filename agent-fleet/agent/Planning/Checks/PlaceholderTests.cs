using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds the test files that cannot check anything. Their tests assert a fixed failure, so they fail before any code exists and
/// the fail-first check would accept them while proving nothing about the step.
/// </summary>
internal static partial class PlaceholderTests
{
    // Statements that fail whatever the code does. assert.fail, Assert.Fail, self.fail and pytest.fail are not among them: they are
    // used inside try or catch blocks to say that a line must not be reached. NeverPasses finds the ones that are always reached.
    private static readonly Regex Statement = new(
        @"(?:assert\.ok\(false|assert\(false|assert\.equal\(true, false|assert\.strictEqual\(true, false|expect\(true\)\.toBe\(false|" +
        @"expect\(false\)\.toBe\(true|throw new Error\([""'`](?i:not implemented|todo)|\bassert False\b|self\.assertTrue\(False|" +
        @"self\.assertFalse\(True|Assert\.True\(false|Assert\.False\(true)\b",
        RegexOptions.CultureInvariant);

    private static readonly Regex TestOpener = new(
        @"^(?:test|it|specify)(?:\.only|\.skip)?\(|^def test_|^\[(?:Fact|Theory|Test|TestCase)(?:\(|\])",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// One line per test that can never pass, or else one line per placeholder statement when the file is mostly placeholders.
    /// Commented-out lines are skipped.
    /// </summary>
    internal static IReadOnlyList<string> Find(string relativePath, string text)
    {
        // One such test is enough: no code can make the step that has to pass it succeed.
        if (NeverPasses(relativePath, text) is { Count: > 0 } hopeless) return hopeless;

        var placeholders = new List<string>();
        int tests = 0;
        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            string line = lines[index].Trim();
            // A commented-out statement or test is not part of what the file checks.
            if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('#')) continue;
            if (TestOpener.IsMatch(line)) tests++;
            if (Statement.IsMatch(line))
            {
                placeholders.Add(Shown(relativePath, index, line));
            }
        }

        // A file is a placeholder file only when most of its tests are placeholders. One stub in a branch among real tests is not a
        // file that checks nothing, and a file with no tests at all is not judged here.
        if (tests > 0 && placeholders.Count * 2 >= tests) return placeholders;
        return [];
    }

    // The JavaScript and TypeScript tests that reach a call to assert.fail on every path: nothing in the test can jump past it.
    private static IReadOnlyList<string> NeverPasses(string relativePath, string text)
    {
        if (!ScriptFile().IsMatch(relativePath)) return [];

        // Comments and strings become blanks, so that braces and words in them do not count and line numbers stay the same.
        string code = CommentOrString().Replace(text, found => LineCharacter().Replace(found.Value, " "));
        var found = new List<string>();
        foreach (Match opener in TestBody().Matches(code))
        {
            string body = code[(opener.Index + opener.Length)..EndOfBlock(code, opener.Index + opener.Length)];
            Match fail = AlwaysFails().Match(body);
            if (!fail.Success || MayNotReach().IsMatch(body[..fail.Index]) || Catches().IsMatch(body)) continue;
            int line = code.AsSpan(0, opener.Index + opener.Length + fail.Index).Count('\n');
            found.Add(Shown(relativePath, line, text.Split('\n')[line].Trim()));
        }

        return found;
    }

    private static string Shown(string relativePath, int index, string line) =>
        $"{relativePath} line {index + 1}: {(line.Length <= 120 ? line : line[..120])}";

    // The position of the brace that closes the block which starts at the given position, or the end of the text.
    private static int EndOfBlock(string code, int start)
    {
        int depth = 1;
        for (int index = start; index < code.Length; index++)
        {
            if (code[index] == '{') depth++;
            else if (code[index] == '}' && --depth == 0) return index;
        }

        return code.Length;
    }

    [GeneratedRegex(@"(?i)\.[cm]?[jt]sx?$")]
    private static partial Regex ScriptFile();

    [GeneratedRegex(@"//[^\r\n]*|/\*[\s\S]*?\*/|'(?:[^'\\\r\n]|\\.)*'|""(?:[^""\\\r\n]|\\.)*""|`(?:[^`\\]|\\[\s\S])*`")]
    private static partial Regex CommentOrString();

    [GeneratedRegex(@"[^\n]")]
    private static partial Regex LineCharacter();

    [GeneratedRegex(@"(?<![\w$.])(?:test|it|specify)(?:\.only)?\s*\(\s*,\s*(?:async\s*)?(?:\([^(){}]*\)\s*=>|function\s*\([^(){}]*\))\s*\{")]
    private static partial Regex TestBody();

    [GeneratedRegex(@"(?<![\w$.])(?:assert\.fail|expect\.fail|assert\.ok\s*\(\s*false|assert\s*\(\s*false)\b")]
    private static partial Regex AlwaysFails();

    // A branch, a loop, a function of its own, a way out, or a mark for a test that is expected to fail.
    [GeneratedRegex(@"\b(?:if|else|for|while|switch|case|return|function|skip|todo)\b|=>|\?|&&|\|\|")]
    private static partial Regex MayNotReach();

    [GeneratedRegex(@"\bcatch\b")]
    private static partial Regex Catches();
}
