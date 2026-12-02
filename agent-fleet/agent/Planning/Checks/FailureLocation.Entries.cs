using System.Text;

namespace AgentFleet;

/// <summary>
/// Builds the where-it-failed section from the located frames, grouped by test, and fits the entries within a
/// length limit.
/// </summary>
internal static partial class FailureLocation
{
    // The frames the output names inside the project, each file and line once, with the lines of each file that is read.
    private static List<(string Path, int Line, string[] Lines)> LocateFrames(string output, string root)
    {
        var located = new List<(string Path, int Line, string[] Lines)>();
        foreach ((string path, int line) in Frames(WithoutTestDeclarations(output)))
        {
            if (IsDependency(path) || located.Count == MaxFrames)
            {
                continue;
            }

            if (Read(root, path, line) is { } frame && !located.Any(known => known.Path == frame.Path && known.Line == frame.Line))
            {
                located.Add(frame);
            }
        }

        return located;
    }

    private static List<Entry> EntriesFor(IEnumerable<(string Path, int Start, int Last, string[] Lines)> groups, Func<string, bool>? writtenHere)
    {
        var entries = new List<Entry>();
        foreach ((string path, int start, int last, string[] lines) in groups)
        {
            // A test file the step wrote may be the wrong part even when only its failing line can be shown.
            string? own = writtenHere?.Invoke(path) == true && TestPaths.IsTestPath(path) ? path : null;
            var single = new Entry($"- {path} line {last}: {SourceLine(lines, last)}", false, own);
            if (start == 0)
            {
                entries.Add(single);
                continue;
            }

            var block = new Entry(TestBlock(path, start, last, lines), true, writtenHere?.Invoke(path) == true ? path : null);
            entries.Add(block.Text.Length + Heading.Length + ReservedCharacters <= MaxTextCharacters ? block : single);
        }

        return entries;
    }

    // The first entries that fit the text limit, in order; Compose says how many were left out.
    private static string ComposeWithinLimit(IReadOnlyList<Entry> entries)
    {
        int shown = 0;
        while (shown < entries.Count && Compose(entries, shown + 1).Length <= MaxTextCharacters)
        {
            shown++;
        }

        return Compose(entries, shown);
    }

    /// <summary>One failing location. OwnPath is the test file when the step being worked on wrote it, otherwise null.</summary>
    private sealed record Entry(string Text, bool IsTest, string? OwnPath);

    private static string Compose(IReadOnlyList<Entry> entries, int shown)
    {
        var text = new StringBuilder(Heading);
        for (int index = 0; index < shown; index++)
        {
            text.Append('\n').Append(entries[index].Text);
        }

        if (shown < entries.Count)
        {
            text.Append($"\n({entries.Count - shown} more failing locations not shown)");
        }

        string[] own = entries.Take(shown).Where(entry => entry.OwnPath is not null).Select(entry => entry.OwnPath!).Distinct().ToArray();
        if (own.Length > 0)
        {
            text.Append($"\nYou wrote {string.Join(", ", own)} in this step. If a test asks for more than the step's text says, or contradicts " +
                        "behaviour the project's older tests keep, the test is the wrong part: correct the test, not the code. Do not weaken a check the step's text asks for.");
        }

        if (entries.Take(shown).Any(entry => entry.IsTest && entry.OwnPath is null))
        {
            text.Append(own.Length > 0
                ? "\nThe inputs and comments in the other tests are the rules the code has to meet."
                : "\nThe inputs and comments in these tests are the rules the code has to meet.");
        }

        return text.ToString();
    }

    private const string Heading = "Where it failed (each failing test as written, or the source line a stack frame names):";
}
