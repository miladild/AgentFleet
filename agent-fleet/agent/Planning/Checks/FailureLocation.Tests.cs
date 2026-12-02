using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Finds where the test that holds a failing line starts and ends, so the report shows the whole test as written.
/// </summary>
internal static partial class FailureLocation
{
    // A line that opens a test: test(, it(, specify( and their .only, .skip and .each forms; Python def test_; a .NET test attribute.
    [GeneratedRegex(@"^\s*(?:(?:test|it|specify)(?:\.\w+)*\s*\(|(?:async\s+)?def test_|\[(?:Fact|Theory|Test|TestCase)\b)")]
    private static partial Regex TestOpener();

    // A block that closes in the first column: "});", "}", ")" and the like.
    [GeneratedRegex(@"^[})\]][)\]};,\s]*$")]
    private static partial Regex ClosedBlock();

    // Frames in the same test are one block, which runs down to the last of their lines.
    private static List<(string Path, int Start, int Last, string[] Lines)> GroupByTest(IEnumerable<(string Path, int Line, string[] Lines)> located)
    {
        var groups = new List<(string Path, int Start, int Last, string[] Lines)>();
        foreach ((string path, int line, string[] lines) in located)
        {
            int start = TestStart(lines, line);
            int index = start == 0 ? -1 : groups.FindIndex(group => group.Path == path && group.Start == start);
            if (index < 0)
            {
                groups.Add((path, start, line, lines));
            }
            else
            {
                groups[index] = (groups[index].Path, groups[index].Start, Math.Max(groups[index].Last, line), groups[index].Lines);
            }
        }

        return groups;
    }

    // The line that opens the test a failing line sits in, looking at the line itself and up to MaxTestLinesUp lines above; 0 when none does.
    private static int TestStart(string[] lines, int line)
    {
        for (int index = line; index >= Math.Max(1, line - MaxTestLinesUp); index--)
        {
            if (TestOpener().IsMatch(lines[index - 1]))
            {
                return index;
            }

            // A block that closes in the first column ends the test above it: the failing line is not inside that test.
            if (index < line && ClosedBlock().IsMatch(lines[index - 1]))
            {
                return 0;
            }
        }

        return 0;
    }

    private static string TestBlock(string path, int first, int last, string[] lines)
    {
        var text = new StringBuilder($"- {path} lines {first}-{last} (the failing test as written):");
        for (int index = first; index <= last; index++)
        {
            text.Append($"\n  {index}: {Cut(lines[index - 1].TrimEnd())}");
        }

        return text.ToString();
    }
}
