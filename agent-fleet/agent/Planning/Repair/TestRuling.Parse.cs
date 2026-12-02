using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Reads a ruler's reply: finds its one verdict line and, for a code-wrong verdict, the paragraph that follows it.
/// </summary>
internal static partial class TestRuling
{
    /// <summary>Reads a ruler's reply. Anything that is not one clear verdict in the expected form is NoVerdict.</summary>
    public static TestRulingVerdict Parse(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return TestRulingVerdict.None;
        }

        string[] lines = LinesOf(reply);
        if (FindVerdict(lines) is not { } found)
        {
            return TestRulingVerdict.None;
        }

        if (found.Kind == CodeWrongVerdict)
        {
            return CodeWrongOf(lines, found);
        }

        List<TestFileText>? files = FilesFrom(lines, found.Line + 1);
        return files is { Count: > 0 } ? new TestRulingVerdict(TestRulingKind.TestWrong, files, string.Empty) : TestRulingVerdict.None;
    }

    /// <summary>
    /// Reads the reply to the request for the verdict alone: its verdict line, and for code-wrong the paragraph after it. A test-wrong
    /// verdict comes back with no files whatever follows it. The corrected files are asked for in a further request (ParseFiles), and
    /// a reply cut short by its cap must not be read as a broken file.
    /// </summary>
    public static TestRulingVerdict ParseVerdictOnly(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return TestRulingVerdict.None;
        }

        string[] lines = LinesOf(reply);
        if (FindVerdict(lines) is not { } found)
        {
            return TestRulingVerdict.None;
        }

        return found.Kind == CodeWrongVerdict
            ? CodeWrongOf(lines, found)
            : new TestRulingVerdict(TestRulingKind.TestWrong, [], string.Empty);
    }

    /// <summary>
    /// How many fenced blocks a reply held (a block that never closes counts as one) and how many of its lines are FILE lines, as the
    /// lenient reading sees them. Written to the run log when a corrected-files reply gives no file.
    /// </summary>
    internal static (int Fences, int FileLines) CountShape(string? reply)
    {
        if (string.IsNullOrEmpty(reply))
        {
            return (0, 0);
        }

        string[] lines = LinesOf(reply);
        return (BlocksOf(lines).Count, lines.Count(line => FileLine().IsMatch(PlainFileLine(line))));
    }

    /// <summary>The verdict a reply gives: the line it is on, its kind, and the later lines that repeat the same code-wrong verdict.</summary>
    private readonly record struct FoundVerdict(int Line, string Kind, HashSet<int> Repeats);

    private static string[] LinesOf(string reply) => reply.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    // The one verdict a reply gives, or null. Two different verdicts are not a clear answer. The same code-wrong verdict said again is:
    // its paragraph is what follows the first one. A repeated test-wrong verdict carries two sets of files, so it stays unclear.
    private static FoundVerdict? FindVerdict(string[] lines)
    {
        var verdicts = new List<(int Line, string Kind)>();
        for (int index = 0; index < lines.Length; index++)
        {
            if (VerdictLine().Match(PlainVerdictText(lines[index])) is { Success: true } match)
            {
                verdicts.Add((index, match.Groups["kind"].Value.ToUpperInvariant()));
            }
        }

        bool repeatedCodeWrong = verdicts.Count > 1 && verdicts.All(verdict => verdict.Kind == CodeWrongVerdict);
        if (verdicts.Count != 1 && !repeatedCodeWrong)
        {
            return null;
        }

        return new FoundVerdict(verdicts[0].Line, verdicts[0].Kind, verdicts.Skip(1).Select(verdict => verdict.Line).ToHashSet());
    }

    // The paragraph after a code-wrong verdict line, without the lines that repeat the verdict. NoVerdict when it is empty, or when it
    // only repeats the format line of the prompt.
    private static TestRulingVerdict CodeWrongOf(string[] lines, FoundVerdict found)
    {
        string paragraph = string.Join('\n', lines.Where((_, index) => index > found.Line && !found.Repeats.Contains(index))).Trim();
        return paragraph.Length == 0 || RepeatsTemplate(paragraph)
            ? TestRulingVerdict.None
            : new TestRulingVerdict(TestRulingKind.CodeWrong, [], Cut(paragraph, MaxParagraphCharacters));
    }

    // A model often wraps the verdict line in markdown (**VERDICT: CODE-WRONG**) or ends it with a full stop. The line is read without
    // the emphasis marks, list bullet and end punctuation; anything else on the line still makes it not a verdict line.
    private static string PlainVerdictText(string line) =>
        line.Replace("*", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal)
            .Trim().TrimStart('-', '#', '>', ' ').TrimEnd('.', '!', ' ');

    private static string Cut(string text, int limit) =>
        text.Length <= limit ? text : text[..Math.Max(0, limit)] + "\n[the rest is cut]";

    [GeneratedRegex(@"^VERDICT:\s*(?<kind>TEST-WRONG|CODE-WRONG)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex VerdictLine();
}
