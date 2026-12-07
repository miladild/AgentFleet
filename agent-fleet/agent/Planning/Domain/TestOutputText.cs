using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>Patterns for lines of test-runner output that plan failure reading and dispute reading both need.</summary>
internal static partial class TestOutputText
{
    /// <summary>The "failing tests:" header the spec reporter prints before its summary of failures.</summary>
    [GeneratedRegex(@"^✖ failing tests:\s*$")]
    internal static partial Regex SpecFailingHeader();

    /// <summary>A name that is only a test file (with an optional line number), not a test.</summary>
    [GeneratedRegex(@"(?i)(?:^|[/\\])\S+\.(?:[cm]?[jt]sx?|py|cs)(?::\d+)?$")]
    internal static partial Regex BareTestFile();
}
