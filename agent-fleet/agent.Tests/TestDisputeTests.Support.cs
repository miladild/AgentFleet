using System.Text;

namespace AgentFleet.Tests;

public sealed partial class TestDisputeTests
{
    private const string LimitTestsText =
        "public class LimitTests\n" +
        "{\n" +
        "    [Fact]\n" +
        "    public void Rejects_over_limit() { }\n" +
        "\n" +
        "    [Fact]\n" +
        "    public void Accepts_at_limit() { }\n" +
        "}\n";

    private const string RejectsFailure = "Failed LimitTests.Rejects_over_limit [5 ms]";
    private static readonly TestFileText Frozen = new("tests/LimitTests.cs", LimitTestsText);
    private static readonly TestFileText[] FrozenFiles = [Frozen];

    private static TestRulingDue Due(string? output = RejectsFailure, bool testFirstOn = true, bool ordinary = true, bool hasFrozen = true,
        bool disputed = true, int rulings = 0, int asks = 0, IReadOnlyList<TestFileText>? frozen = null) =>
        TestDispute.Evaluate(new TestDisputeState(testFirstOn, ordinary, hasFrozen, disputed, new RulingTally(rulings, asks)), output, frozen ?? FrozenFiles);

    private static TestFileText Limit(string text) => new("tests/LimitTests.cs", text);

    private static string Numbered(int count) => string.Concat(Enumerable.Range(1, count).Select(number => "// line " + number + "\n"));

    // A long test file: the test under dispute, then comment lines that a correction may or may not remove.
    private static string LongTest(int comments) =>
        "public class LimitTests\n{\n    [Fact]\n    public void Rejects_over_limit() { }\n" + Numbered(comments) + "}\n";

    private static TestFileText BigFrozenFile()
    {
        var text = new StringBuilder("public class BigTests\n{\n");
        for (int index = 0; index < 40; index++)
        {
            text.Append($"    [Fact]\n    public void Frozen_case_{index:00}() {{ }}\n\n");
        }

        text.Append("}\n");
        return new TestFileText("tests/BigTests.cs", text.ToString());
    }
}
