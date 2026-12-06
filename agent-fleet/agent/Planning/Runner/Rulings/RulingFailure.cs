using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The failure a ruling was made for, as one short line: the first error a failing check printed (its class and message) with
/// the numbers blanked, so a changed count or timing is the same failure and a different error is not. The name of the failing test
/// is kept after the message, because the same message in another test is another failure; its line in the file is not, since editing
/// the test moves it and the failure is the same. A ruling note describes
/// that failure. Measured: a note that said the code must change went on leading every message for 13 rounds after the check had
/// moved from a failed comparison to a TypeError at an earlier line of the test, so it described something no longer there.
/// </summary>
internal static partial class RulingFailure
{
    /// <summary>The most characters of a failure line.</summary>
    internal const int MaxCharacters = 160;

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiEscape();

    // "AssertionError [ERR_ASSERTION]: message", "TypeError: message", "Error: message", "System.InvalidOperationException: message".
    // A test's own name ("✖ rejects TypeError: bad input") does not start the line, so it is not read as an error.
    [GeneratedRegex(@"^\s*(?<name>(?:[A-Za-z_$][\w$.]*)?(?:Error|Exception))(?<code>\s*\[[\w-]+\])?:\s*(?<message>.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorStart();

    [GeneratedRegex(@"\d+(?:\.\d+)?")]
    private static partial Regex Number();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    /// <summary>
    /// The first error line of a failing check, with its numbers blanked and its length capped, or null when the output prints none
    /// (a timeout, a build message, another runner's wording). A comparison header that ends in a colon takes the line after it
    /// (the values compared), because the header alone is the same for every failed comparison.
    /// </summary>
    internal static string? Line(string? checkOutput)
    {
        if (string.IsNullOrWhiteSpace(checkOutput))
        {
            return null;
        }

        string[] lines = AnsiEscape().Replace(checkOutput, string.Empty).Split('\n');
        for (int index = 0; index < lines.Length; index++)
        {
            Match start = ErrorStart().Match(lines[index].TrimEnd('\r'));
            if (!start.Success)
            {
                continue;
            }

            string message = start.Groups["message"].Value;
            if (message.Length == 0 || message.EndsWith(':'))
            {
                for (int next = index + 1; next < lines.Length; next++)
                {
                    string candidate = lines[next].Trim();
                    if (candidate.Length == 0)
                    {
                        continue;
                    }

                    message = $"{message} {candidate}".Trim();
                    break;
                }
            }

            string line = Whitespace().Replace($"{start.Groups["name"].Value}{start.Groups["code"].Value}: {message}", " ");
            line = Number().Replace(line, "#");
            string test = FailingTest(lines, index) is { } found ? TestSeparator + found : string.Empty;
            int room = Math.Max(1, MaxCharacters - test.Length);
            return (line.Length > room ? line[..room] : line) + test;
        }

        return null;
    }

    /// <summary>Written between the message and the name of the failing test in a failure line.</summary>
    internal const string TestSeparator = " | test: ";

    /// <summary>The most characters of the failing test's name in a failure line.</summary>
    internal const int MaxTestNameCharacters = 60;

    // A failed test's title as a runner prints it: "✖ title (12.3ms)" (node), "Failed Suite.title [12 ms]" (dotnet).
    [GeneratedRegex(@"^\s*(?:[✖✗×]|Failed)\s+(?<name>\S.*?)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex FailedTestLine();

    [GeneratedRegex(@"\s*[(\[]\s*\d+(?:\.\d+)?\s*m?s\s*[)\]]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingDuration();

    // The name of the failing test: the nearest failed-test line before the error line, whitespace-normalised, its duration dropped,
    // its digits blanked and its length capped. The position of the assertion is not used: editing a test moves its lines, and the
    // same test failing with the same error is the same failure.
    private static string? FailingTest(string[] lines, int errorLine)
    {
        for (int index = errorLine - 1; index >= 0; index--)
        {
            Match match = FailedTestLine().Match(lines[index].TrimEnd('\r'));
            if (!match.Success)
            {
                continue;
            }

            string name = TrailingDuration().Replace(match.Groups["name"].Value, string.Empty);
            if (name.StartsWith("failing tests", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            name = Number().Replace(Whitespace().Replace(name, " ").Trim(), "#");
            if (name.Length == 0)
            {
                return null;
            }

            return name.Length > MaxTestNameCharacters ? name[..MaxTestNameCharacters] : name;
        }

        return null;
    }

    // A failure line written before names were kept ends after the message, or carries the position of the assertion (" @ test/x.ts:56").
    [GeneratedRegex(@"\s@\s\S+:\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex LegacyPosition();

    // The message part of a failure line, without the test name (or the legacy position).
    private static string MessageOf(string line)
    {
        int at = line.LastIndexOf(TestSeparator, StringComparison.Ordinal);
        return LegacyPosition().Replace(at < 0 ? line : line[..at], string.Empty);
    }

    // The test name of a failure line, or null when it has none.
    private static string? TestOf(string line)
    {
        int at = line.LastIndexOf(TestSeparator, StringComparison.Ordinal);
        return at < 0 ? null : line[(at + TestSeparator.Length)..];
    }

    // Two messages are the same when equal, or when one is the other cut short (a line is capped, and the cap once left no room for a position).
    private static bool SameMessage(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return true;
        }

        string shorter = left.Length <= right.Length ? left : right;
        string longer = ReferenceEquals(shorter, left) ? right : left;
        return shorter.Length >= MaxCharacters - 70 && longer.StartsWith(shorter, StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether a ruling made for the stored failure line still describes the check's failure. It does when no line was stored (a
    /// ruling written before lines were kept), when the check prints no readable error line, and when the line (message and test name) is the same. A stored line without a test name, or with the older position of the assertion, compares on
    /// its message only.
    /// </summary>
    internal static bool StillApplies(string? storedLine, string? checkOutput)
    {
        if (string.IsNullOrEmpty(storedLine))
        {
            return true;
        }

        if (Line(checkOutput) is not { } now)
        {
            return true;
        }

        // Test names are compared only when both lines have one; otherwise the messages alone decide.
        string? storedTest = TestOf(storedLine);
        string? nowTest = TestOf(now);
        if (storedTest is not null && nowTest is not null && !string.Equals(storedTest, nowTest, StringComparison.Ordinal))
        {
            return false;
        }

        return SameMessage(MessageOf(storedLine), MessageOf(now));
    }
}
