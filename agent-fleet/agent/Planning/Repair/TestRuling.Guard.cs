using System.Text;

namespace AgentFleet;

/// <summary>Checks that corrected test files are safe to write, and formats the files as text for the ruling prompt.</summary>
internal static partial class TestRuling
{
    /// <summary>
    /// Accepts a correction only when every corrected path is a frozen file that holds a failing test (exact path), the
    /// content is not empty and at most twice the old size plus 4000 characters, and it still holds every test name the
    /// old file had, except the names a failing item names. Returns null when accepted, else the reason it is refused.
    /// </summary>
    public static string? Guard(IReadOnlyList<TestFileText> oldFiles, IReadOnlyList<TestFileText> correctedFiles, IReadOnlyList<string> failingItems)
    {
        if (correctedFiles.Count == 0)
        {
            return "the ruling gave no corrected file";
        }

        IReadOnlyList<TestFileText> holding = TestDispute.Holding(oldFiles, failingItems);
        foreach (TestFileText corrected in correctedFiles)
        {
            TestFileText? old = holding.FirstOrDefault(file => string.Equals(file.Path, corrected.Path, StringComparison.Ordinal));
            if (old is null)
            {
                return $"{corrected.Path} is not a frozen test file that holds a failing test";
            }

            string? refusal = RefusalFor(old, corrected, failingItems);
            if (refusal is not null)
            {
                return refusal;
            }
        }

        return null;
    }

    /// <summary>The reason one corrected file is refused against its old version, or null when the correction may be written.</summary>
    private static string? RefusalFor(TestFileText old, TestFileText corrected, IReadOnlyList<string> failingItems)
    {
        if (string.IsNullOrWhiteSpace(corrected.Text))
        {
            return $"{corrected.Path} would be empty";
        }

        if (corrected.Text.Length > 2 * old.Text.Length + 4000)
        {
            return $"{corrected.Path} would be more than twice its old size plus 4000 characters";
        }

        LineChange change = LineDiff.Compute(old.Text, corrected.Text);
        if (change.TooLarge)
        {
            return $"{corrected.Path} is too large to compare with its correction";
        }

        if (change.Added.Count == 0 && change.Removed.Count == 0)
        {
            return $"{corrected.Path} is the same as the old file, so the correction changes nothing";
        }

        if (change.Removed.Count > Math.Max(10, 0.3 * change.OldLines))
        {
            return $"{corrected.Path}: the correction would change too much of the old file to be a correction";
        }

        return DroppedTestRefusal(old, corrected, failingItems);
    }

    /// <summary>A test the old file had that the correction drops, unless a failing item under dispute names it.</summary>
    private static string? DroppedTestRefusal(TestFileText old, TestFileText corrected, IReadOnlyList<string> failingItems)
    {
        IReadOnlyList<string> kept = TestDispute.TestNamesOf(corrected);
        foreach (string name in TestDispute.TestNamesOf(old))
        {
            if (failingItems.Any(item => TestDispute.Matches(item, name)))
            {
                continue;
            }

            if (!kept.Contains(name, StringComparer.Ordinal))
            {
                return $"{corrected.Path} would drop the test {name}, which is not under dispute";
            }
        }

        return null;
    }

    private static void AppendFile(StringBuilder text, string path, string content)
    {
        text.AppendLine($"FILE: {path}");
        AppendFenced(text, content.TrimEnd());
    }

    // The fence is one backtick longer than any run of backticks in the content, so a line of backticks in a file or in the
    // check's output cannot close the block early and put the rest of the text outside it.
    private static void AppendFenced(StringBuilder text, string content)
    {
        string fence = new('`', Math.Max(3, LongestBacktickRun(content) + 1));
        text.AppendLine(fence);
        text.AppendLine(content.TrimEnd());
        text.AppendLine(fence);
    }

    private static int LongestBacktickRun(string text)
    {
        int longest = 0;
        int run = 0;
        foreach (char character in text)
        {
            run = character == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    // The check's paths are shown relative to the project folder, so the ruler sees the same names the step's model did.
    private static string ProjectRelative(string? output, PlanRecord plan)
    {
        string text = output ?? string.Empty;
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return text;
        }

        string root = Path.TrimEndingDirectorySeparator(plan.WorkingDirectory);
        foreach (string prefix in new[] { root + "\\", root + "/" })
        {
            text = text.Replace(prefix, string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        return text;
    }
}
