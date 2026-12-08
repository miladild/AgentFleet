using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Patterns for lines of test-runner output that plan failure reading and dispute reading both need, and the cleaning of that output.</summary>
internal static partial class TestOutputText
{
    /// <summary>The "failing tests:" header the spec reporter prints before its summary of failures.</summary>
    [GeneratedRegex(@"^✖ failing tests:\s*$")]
    internal static partial Regex SpecFailingHeader();

    /// <summary>A name that is only a test file (with an optional line number), not a test.</summary>
    [GeneratedRegex(@"(?i)(?:^|[/\\])\S+\.(?:[cm]?[jt]sx?|py|cs)(?::\d+)?$")]
    internal static partial Regex BareTestFile();

    /// <summary>
    /// Returns the output without its ANSI colour and cursor codes (ESC, "[", parameter bytes, intermediate bytes, one final
    /// byte), or the empty string for null.
    /// </summary>
    /// <param name="text">The output to clean; null is read as empty.</param>
    /// <returns>The text with every control sequence removed.</returns>
    internal static string StripAnsi(string? text) => AnsiSequence().Replace(text ?? string.Empty, string.Empty);

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiSequence();
}
