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

    // A line that says one test, or one test file, passed: node, jest and vitest ("✔ name (3ms)", "✓ name", "√ name"), TAP ("ok 12 - name"),
    // jest and pytest -rA ("PASS file", "PASSED name"), pytest -v ("a.py::name PASSED [ 50%]"), dotnet test ("Passed name [12 ms]"),
    // go ("--- PASS: Name") and cargo or unittest ("name ... ok"). A summary ("Passed!  - Failed: 0", "ℹ pass 9") is not one.
    [GeneratedRegex(@"^\s*(?:[✔✓√]\s+(?<name>\S.*?)|ok\s+\d+\s+(?:-\s+)?(?<name>\S.*?)|PASS(?:ED)?\s+(?<name>\S.*?)|(?<name>\S+::\S.*?)\s+PASSED(?:\s+\[\s*\d+%\])?|[Pp]assed\s+(?<name>\S.*?\s[\[(][<\s]*\d[\d.,]*\s*m?s[\])])|---\s+PASS:\s+(?<name>\S.*?)|(?:test\s+)?(?<name>\S.*?)\s\.\.\.\sok)\s*$")]
    private static partial Regex PassedTestLine();

    /// <summary>The name on a line that a test runner marks as passed, or null for any other line. Such a line reports no failure, whatever words the name uses.</summary>
    internal static string? PassedTestName(string line) =>
        PassedTestLine().Match(StripAnsi(line)) is { Success: true } passed ? passed.Groups["name"].Value : null;

    // What a runner prints after a test file's name: "(5 tests)", "(5.1 s)", "12ms".
    [GeneratedRegex(@"(?:\s+(?:\([^)]*\)|\d+(?:\.\d+)?\s*m?s))+$")]
    private static partial Regex FileResultSuffix();

    /// <summary>True when the name on a passed line is a whole test file ("test/a.test.ts (5 tests) 12ms") and not a test.</summary>
    internal static bool IsTestFileResult(string name) => BareTestFile().IsMatch(FileResultSuffix().Replace(name, string.Empty));

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiSequence();
}
