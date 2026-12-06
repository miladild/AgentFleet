using System.Globalization;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>One test line of a node test run: the test's name, whether it failed, and how long it took when the line says so.</summary>
/// <param name="Name">The test's name as the runner printed it.</param>
/// <param name="Failed">True for a line the runner marked as failing.</param>
/// <param name="Milliseconds">The duration in milliseconds, or null when the line printed none.</param>
internal sealed record TestRunLine(string Name, bool Failed, double? Milliseconds);

/// <summary>
/// Reads what a node test run printed before its command was killed: which tests failed, which took long, and whether any error is
/// shown. A test that waits for something that never happens prints a long duration (or none) and no error, so the retry needs to
/// be told which test it is instead of being told to fix an assertion that does not exist.
/// </summary>
internal static partial class TestRunFindings
{
    /// <summary>A test that took at least this long is flagged: the runner's own tests finish in milliseconds.</summary>
    internal const double SlowMilliseconds = 5000;

    /// <summary>The header node prints above its list of failures; it carries the failure mark but is not a test.</summary>
    private const string SummaryHeader = "failing tests:";

    // A test line of the spec reporter: a tick or cross, the name, and (optionally) the duration in brackets.
    [GeneratedRegex(@"^\s*(?<mark>[✔✖✓✗×])\s+(?<name>.+?)(?:\s+\((?<ms>\d+(?:\.\d+)?)\s*ms\))?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TestLine();

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiEscape();

    // The ways a test that never ends is reported when the runner stops it: not a failing check of the code under test.
    [GeneratedRegex(@"timed out|still pending|cancelledByParent", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HangMarker();

    // An assertion failure or an error thrown by the code.
    [GeneratedRegex(@"AssertionError|ERR_ASSERTION|\b[A-Za-z]*Error\b:", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorShown();

    /// <summary>
    /// The test lines of one or more outputs of the same run, each test once (a failing line wins over a passing one, the longest
    /// duration over a shorter one), in the order they were first printed.
    /// </summary>
    /// <param name="outputs">What the run printed, for example the part before the kill and the forced-exit rerun.</param>
    internal static IReadOnlyList<TestRunLine> Lines(params string?[] outputs)
    {
        var lines = new List<TestRunLine>();
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string? output in outputs.Where(text => !string.IsNullOrWhiteSpace(text)))
        {
            foreach (string line in AnsiEscape().Replace(output!, string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                Match match = TestLine().Match(line);
                if (!match.Success)
                {
                    continue;
                }

                string name = match.Groups["name"].Value.Trim();
                if (SummaryHeader.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool failed = match.Groups["mark"].Value is "✖" or "✗" or "×";
                double? milliseconds = match.Groups["ms"].Success
                    ? double.Parse(match.Groups["ms"].Value, CultureInfo.InvariantCulture)
                    : null;
                if (indexByName.TryGetValue(name, out int index))
                {
                    TestRunLine earlier = lines[index];
                    failed |= earlier.Failed;
                    milliseconds = earlier.Milliseconds is { } before && before > (milliseconds ?? 0) ? before : milliseconds;
                    lines[index] = new TestRunLine(name, failed, milliseconds);
                }
                else
                {
                    indexByName[name] = lines.Count;
                    lines.Add(new TestRunLine(name, failed, milliseconds));
                }
            }
        }

        return lines;
    }

    /// <summary>
    /// Whether the output shows an assertion failure or an error the code threw. A report that a test timed out, was cancelled by its
    /// parent or never resolved its promise is not one: nothing was wrong that the output points to.
    /// </summary>
    /// <param name="outputs">What the run printed.</param>
    internal static bool ErrorIsShown(params string?[] outputs) =>
        outputs.Any(output => !string.IsNullOrWhiteSpace(output) &&
            AnsiEscape().Replace(output, string.Empty).Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Any(line => !HangMarker().IsMatch(line) && ErrorShown().IsMatch(line)));

    /// <summary>A duration for a message: seconds with one decimal from one second on, otherwise whole milliseconds.</summary>
    /// <param name="milliseconds">The duration in milliseconds.</param>
    internal static string Duration(double milliseconds) => milliseconds >= 1000
        ? (milliseconds / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " s"
        : milliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms";
}
