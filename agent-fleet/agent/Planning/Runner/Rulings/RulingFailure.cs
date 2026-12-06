using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The failure a ruling was made for, as one short line: the first error a failing check printed (its class and message) with
/// the numbers blanked, so a changed count or timing is the same failure and a different error is not. The position of the failing
/// assertion (file and line) is kept after the message, because the same message at another assertion is another failure. A ruling note describes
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
            string position = PositionAfter(lines, index) is { } found ? PositionSeparator + found : string.Empty;
            int room = Math.Max(1, MaxCharacters - position.Length);
            return (line.Length > room ? line[..room] : line) + position;
        }

        return null;
    }

    /// <summary>Written between the message and the position of the failing assertion in a failure line.</summary>
    internal const string PositionSeparator = " @ ";

    [GeneratedRegex(@"(?<file>[\w./\\@-]+\.[A-Za-z]{1,5}):(?:line\s+)?(?<line>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex Position();

    // The first file:line the failure text gives from the error line on (the assertion in the test, ahead of runner internals),
    // with its line number kept, since a different line is a different assertion. Positions inside dependencies are skipped.
    private static string? PositionAfter(string[] lines, int errorLine)
    {
        const int Window = 30;
        for (int index = errorLine; index < lines.Length && index <= errorLine + Window; index++)
        {
            foreach (Match match in Position().Matches(lines[index]))
            {
                string file = match.Groups["file"].Value.Replace('\\', '/');
                if (file.Contains("node_modules/", StringComparison.Ordinal) || file.StartsWith("node:", StringComparison.Ordinal))
                {
                    continue;
                }

                // Only a frame in a test file is the failing assertion; a frame in the code under test moves whenever the code is edited.
                if (!TestPaths.IsTestPath(file))
                {
                    continue;
                }

                return $"{ShortPath(file)}:{match.Groups["line"].Value}";
            }
        }

        return null;
    }

    // The file name and its folder, so the same test file reads the same on every machine whatever its absolute path.
    private static string ShortPath(string file)
    {
        string[] parts = file.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('/', parts.Length > 2 ? parts[^2..] : parts);
    }

    // A failure line written before positions were kept ends after the message; compare it without the position of the current one.
    private static string WithoutPosition(string line)
    {
        int at = line.LastIndexOf(PositionSeparator, StringComparison.Ordinal);
        return at < 0 ? line : line[..at];
    }

    // The position of a failure line, or null when it has none.
    private static string? PositionOf(string line)
    {
        int at = line.LastIndexOf(PositionSeparator, StringComparison.Ordinal);
        return at < 0 ? null : line[(at + PositionSeparator.Length)..];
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
    /// ruling written before lines were kept), when the check prints no readable error line, and when the line is the same.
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

        // Positions are compared only when both lines have one; otherwise the messages alone decide.
        string? storedPosition = PositionOf(storedLine);
        string? nowPosition = PositionOf(now);
        if (storedPosition is not null && nowPosition is not null && !string.Equals(storedPosition, nowPosition, StringComparison.Ordinal))
        {
            return false;
        }

        return SameMessage(WithoutPosition(storedLine), WithoutPosition(now));
    }
}
