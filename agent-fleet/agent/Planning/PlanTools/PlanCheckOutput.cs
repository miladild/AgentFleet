using System.Text;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Shortens what a check printed and reads its exit code.</summary>
internal static partial class PlanCheckOutput
{
    private const int MaxVerifyOutputCharacters = 2500;
    private const int MaxCheckSummaryCharacters = 1500;

    /// <summary>
    /// A long check output as the next attempt sees it. Only the end fits, but the end of a test run is the detail of
    /// its last failure: with four holiday tests failing, the retry was shown one of them and fixed only that. So the
    /// lines that name failures and totals, from the whole output, come before the end.
    /// </summary>
    internal static string Shorten(string result)
    {
        if (result.Length <= MaxVerifyOutputCharacters)
        {
            return result;
        }

        StringBuilder summary = FailureAndTotalLines(result);
        string end = "..." + result[^MaxVerifyOutputCharacters..];
        return summary.Length == 0 ? end : $"Lines naming failures and totals:\n{summary}\nThe end of the output:\n{end}";
    }

    // The lines of a long output that name a failure or a total, each kept once, within the summary's size limit.
    private static StringBuilder FailureAndTotalLines(string result)
    {
        var summary = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool frameWanted = false;
        foreach (string line in result.Split('\n'))
        {
            string text = line.Trim();
            if (text.StartsWith("at ", StringComparison.Ordinal))
            {
                // The first project frame after a failure line is where that failure happened; the frames after it are its callers.
                if (frameWanted && text.Length <= 200 && FailureLocation.NamesProjectFile(text) && seen.Add(text) &&
                    summary.Length + text.Length < MaxCheckSummaryCharacters)
                {
                    summary.Append(text).Append('\n');
                    frameWanted = false;
                }

                continue;
            }

            if (TestOutputText.PassedTestName(text) is not null || !FailureOrTotalLine().IsMatch(text))
            {
                continue;
            }

            frameWanted = true;
            if (text.Length is > 0 and <= 200 && seen.Add(text) && summary.Length + text.Length < MaxCheckSummaryCharacters)
            {
                summary.Append(text).Append('\n');
            }
        }

        return summary;
    }

    // The first line of a command's result: the exit code the shell reported, when it reported one.
    [GeneratedRegex(@"^Exit code: (-?\d+)")]
    private static partial Regex ExitCodeLine();

    /// <summary>The exit code a command's result starts with, or null when the result names none (the command did not report one).</summary>
    internal static int? ExitCodeOf(string result) =>
        ExitCodeLine().Match(result) is { Success: true } match && int.TryParse(match.Groups[1].ValueSpan, out int code) ? code : null;

    // node:test and TAP (✖, "not ok", "ℹ fail 4"), jest and vitest ("Tests: 4 failed"), dotnet test ("Failed!"),
    // pytest ("FAILED"), tsc ("error TS2345").
    [GeneratedRegex(@"✖|✗|\bnot ok\b|\bfail(?:ed|ing|ures?|s)?\b|\berror\b|^(?:#|ℹ)\s*(?:tests|pass|fail)\b|\bTests?:", RegexOptions.IgnoreCase)]
    private static partial Regex FailureOrTotalLine();
}
