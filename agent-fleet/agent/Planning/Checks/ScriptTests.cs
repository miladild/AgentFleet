using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>One test of a JavaScript or TypeScript file.</summary>
/// <param name="Opener">The test's first line up to its body, with its name.</param>
/// <param name="Start">The position where the body starts.</param>
/// <param name="End">The position of the brace that closes the body, or the end of the file.</param>
internal sealed record ScriptTest(string Opener, int Start, int End);

/// <summary>Finds the tests of a JavaScript or TypeScript file.</summary>
internal static partial class ScriptTests
{
    /// <summary>Whether the file is a JavaScript or TypeScript file.</summary>
    internal static bool IsScript(string path) => ScriptFile().IsMatch(path);

    /// <summary>The text with its comments and strings as blanks, so that braces and words in them do not count and positions stay the same.</summary>
    internal static string CodeOnly(string text) => CommentOrString().Replace(text, found => LineCharacter().Replace(found.Value, " "));

    /// <summary>Each call of test, it or specify that has a name and a function with a body.</summary>
    internal static IEnumerable<ScriptTest> In(string text)
    {
        string code = CodeOnly(text);
        return TestOpener().Matches(code).Select(opener =>
        {
            int start = opener.Index + opener.Length;
            return new ScriptTest(text[opener.Index..start], start, EndOfBlock(code, start));
        });
    }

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
    private static partial Regex TestOpener();
}
