using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Reads the corrected test files from a ruler's reply: the FILE lines and the fenced blocks after them.
/// </summary>
internal static partial class TestRuling
{
    /// <summary>
    /// Reads the reply to the request for the complete corrected files: the FILE lines and their fenced blocks, read as Parse reads
    /// them. The reply may open with the test-wrong verdict line again. When the strict form gives no file, a lenient reading is
    /// tried (see LenientFilesFrom), which takes onlyPath as the file of a lone fenced block. A reply with no file is NoVerdict.
    /// </summary>
    /// <param name="reply">The ruler's reply text; a blank reply gives NoVerdict.</param>
    /// <param name="onlyPath">The one test file under dispute, or null when there is not exactly one.</param>
    public static TestRulingVerdict ParseFiles(string? reply, string? onlyPath = null)
    {
        if (string.IsNullOrWhiteSpace(reply))
        {
            return TestRulingVerdict.None;
        }

        string[] lines = LinesOf(reply);
        int position = 0;
        while (position < lines.Length && string.IsNullOrWhiteSpace(lines[position]))
        {
            position++;
        }

        if (position < lines.Length && FindVerdict([lines[position]]) is { Kind: TestWrongVerdict })
        {
            position++;
        }

        // This reply answers a request for the corrected files after the verdict was settled as test-wrong, so a code-wrong line in it
        // is the ruler contradicting itself, not a new ruling. A reply that only argues the code is wrong, with no FILE line naming a
        // file, is still not a corrected test, whatever code it holds. A file it does name is read and the keep check judges it.
        if (FindVerdict(lines) is { Kind: CodeWrongVerdict } && CountShape(reply).FileLines == 0)
        {
            return TestRulingVerdict.None;
        }

        List<TestFileText>? files = FilesFrom(lines, position);
        if (files is not { Count: > 0 })
        {
            files = LenientFilesFrom(lines, onlyPath);
        }

        return files is { Count: > 0 } ? new TestRulingVerdict(TestRulingKind.TestWrong, files, string.Empty) : TestRulingVerdict.None;
    }

    // The FILE line and fenced block pairs from the given line on. Null when the text is not in that form; an empty list when it has none.
    private static List<TestFileText>? FilesFrom(string[] lines, int position)
    {
        var files = new List<TestFileText>();
        while (position < lines.Length)
        {
            if (string.IsNullOrWhiteSpace(lines[position]))
            {
                position++;
                continue;
            }

            Match file = FileLine().Match(lines[position]);
            if (!file.Success || position + 1 >= lines.Length || !OpensFence(lines[position + 1]))
            {
                return null;
            }

            int close = ClosingFence(lines, position + 1);
            if (close < 0)
            {
                return null;
            }

            string path = CleanPath(file.Groups["path"].Value);
            // The same file named twice is not clear.
            if (NamesEarlierFile(files, path))
            {
                return null;
            }

            files.Add(new TestFileText(path, ContentBetween(lines, position + 1, close)));
            position = close + 1;
        }

        return files;
    }

    // Whether a file the reply already gave has this path, so a second block for it makes the reply unclear.
    private static bool NamesEarlierFile(List<TestFileText> files, string path) =>
        files.Any(earlier => string.Equals(earlier.Path, path, StringComparison.OrdinalIgnoreCase));

    // The lenient reading, used when the strict form gives no file. A FILE line (a bullet, bold or backticks around the whole line are
    // taken off) followed, after blank lines, by a fence that closes is a pair, whatever prose lies between the pairs. A fence that never
    // closes is not used. The same path named twice makes the reply unclear, as in the strict form. When there is no pair at all and
    // exactly one test file is under dispute, the reply's one closed fenced block is that file's text. Null when unclear.
    private static List<TestFileText>? LenientFilesFrom(string[] lines, string? onlyPath)
    {
        List<TestFileText>? files = PairedFilesFrom(lines);
        if (files is null || files.Count > 0 || string.IsNullOrWhiteSpace(onlyPath))
        {
            return files;
        }

        (int Open, int Close)[] closed = BlocksOf(lines).Where(block => block.Close >= 0).ToArray();
        return closed is [var only] ? [new TestFileText(onlyPath, ContentBetween(lines, only.Open, only.Close))] : files;
    }

    // The FILE line and fenced block pairs of the lenient reading; null when the same path is named twice.
    private static List<TestFileText>? PairedFilesFrom(string[] lines)
    {
        var files = new List<TestFileText>();
        for (int position = 0; position < lines.Length; position++)
        {
            Match file = FileLine().Match(PlainFileLine(lines[position]));
            if (!file.Success)
            {
                continue;
            }

            int open = position + 1;
            while (open < lines.Length && string.IsNullOrWhiteSpace(lines[open]))
            {
                open++;
            }

            if (open >= lines.Length || !OpensFence(lines[open]))
            {
                continue;
            }

            int close = ClosingFence(lines, open);
            if (close < 0)
            {
                continue;
            }

            string path = CleanPath(file.Groups["path"].Value);
            if (NamesEarlierFile(files, path))
            {
                return null;
            }

            files.Add(new TestFileText(path, ContentBetween(lines, open, close)));
            position = close;
        }

        return files;
    }

    // The fenced blocks of a reply in order, each as the line it opens on and the line that closes it. A block that never closes has
    // Close -1 and is the last one, because the rest of the reply lies inside it.
    private static List<(int Open, int Close)> BlocksOf(string[] lines)
    {
        var blocks = new List<(int Open, int Close)>();
        for (int index = 0; index < lines.Length; index++)
        {
            if (!OpensFence(lines[index]))
            {
                continue;
            }

            int close = ClosingFence(lines, index);
            blocks.Add((index, close));
            if (close < 0)
            {
                break;
            }

            index = close;
        }

        return blocks;
    }

    // The line that closes the fence opened on the given line, or -1 when it never closes.
    private static int ClosingFence(string[] lines, int open)
    {
        for (int close = open + 1; close < lines.Length; close++)
        {
            if (lines[close].Trim() == "```")
            {
                return close;
            }
        }

        return -1;
    }

    private static bool OpensFence(string line) => line.TrimStart().StartsWith("```", StringComparison.Ordinal);

    // The text between a fence's opening and closing lines, with a line break after the last line (empty when the fence holds nothing).
    private static string ContentBetween(string[] lines, int open, int close) =>
        close == open + 1 ? string.Empty : string.Join('\n', lines[(open + 1)..close]) + "\n";

    // A FILE line as the lenient reading sees it: a bullet ("- ") and a bold or backtick wrapper around the whole line are taken off.
    private static string PlainFileLine(string line)
    {
        string text = line.Trim();
        if (text.StartsWith("- ", StringComparison.Ordinal))
        {
            text = text[2..].Trim();
        }

        bool unwrapped = true;
        while (unwrapped)
        {
            unwrapped = false;
            foreach (string mark in new[] { "**", "`" })
            {
                bool wrapped = text.Length > 2 * mark.Length && text.StartsWith(mark, StringComparison.Ordinal) &&
                    text.EndsWith(mark, StringComparison.Ordinal);
                if (wrapped)
                {
                    text = text[mark.Length..^mark.Length].Trim();
                    unwrapped = true;
                }
            }
        }

        return text;
    }

    // The path a FILE line names, cleaned: a path wrapped in backticks or quotes is still the path, backslashes become slashes, and a
    // leading "./" is dropped.
    private static string CleanPath(string raw)
    {
        string path = raw.Trim();
        if (path.Length >= 2 && path[0] is '`' or '"' or '\'' && path[^1] == path[0])
        {
            path = path[1..^1].Trim();
        }

        path = path.Replace('\\', '/');
        if (path.StartsWith("./", StringComparison.Ordinal))
        {
            path = path[2..];
        }

        return path;
    }

    [GeneratedRegex(@"^FILE:\s*(?<path>\S.*?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex FileLine();
}
