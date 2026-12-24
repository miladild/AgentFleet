using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// Builds the check text the model reads after each edit: the failing count or that the project does not load,
/// and the first failure detail.
/// </summary>
internal sealed partial class EditCheckGate
{
    /// <summary>The line that ends every reply the gate changes, in fixed words.</summary>
    internal static string SuffixLine(RoundScore now, RoundScore best, string action) => Suffix(Now(now), best, action);

    /// <summary>How a state reads in the words the model is given: "6 failing", or "does not load".</summary>
    internal static string Now(RoundScore score) => score.Compiles ? $"{score.Failures} failing" : "does not load";

    /// <summary>How the best state reads after "best so far": the failing count, or "does not load".</summary>
    internal static string Best(RoundScore score) => score.Compiles ? score.Failures.ToString() : "does not load";

    /// <summary>The problem lines of a check output: the first error-like line and the lines after it, at most eight and 900 characters. A passing test is no problem, whatever its title says.</summary>
    internal static string ProblemLines(string output)
    {
        string[] lines = output.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n').Where(line => !PassedTest().IsMatch(line)).ToArray();
        int first = Array.FindIndex(lines, line => ProblemLine.IsMatch(line));
        var picked = new List<string>();
        int characters = 0;
        for (int index = Math.Max(first, 0); index < lines.Length && picked.Count < 8; index++)
        {
            string line = lines[index].TrimEnd();
            if (line.Length == 0) continue;
            int room = 900 - characters;
            if (room <= 0) break;
            if (line.Length > room)
            {
                picked.Add(line[..room]);
                break;
            }

            picked.Add(line);
            characters += line.Length + 1;
        }

        return string.Join('\n', picked);
    }

    /// <summary>The expected and actual lines of the first failing assertion, when the output has them.</summary>
    internal static string? FirstFailureDetail(string output)
    {
        string[] lines = output.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n');
        int expected = Array.FindIndex(lines, line => ExpectedLine.IsMatch(line));
        if (expected < 0) return null;
        int start = Math.Max(expected - 1, 0);
        int end = Math.Min(expected + 2, lines.Length - 1);
        string detail = string.Join('\n', lines[start..(end + 1)].Select(line => line.TrimEnd()));
        return detail.Length > 400 ? detail[..400] : detail;
    }

    private static string Suffix(string now, RoundScore best, string action) =>
        $"[Check after this edit: {now}, best so far {Best(best)}. {action}]";

    [GeneratedRegex(@"^\s*(?:[✔✓]|ok \d)")]
    private static partial Regex PassedTest();

    private static string Yes(RoundScore score) => score.Compiles ? "yes" : "no";
}
