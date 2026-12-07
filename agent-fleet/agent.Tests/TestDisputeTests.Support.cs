using System.Text;

namespace AgentFleet.Tests;

// Shared fixtures of the dispute rule tests; each area is its own class (TestDisputeTests*) so the areas run in parallel.
public abstract partial class TestDisputeTestBase : PlanTestBase
{
    internal const string LimitTestsText =
        "public class LimitTests\n" +
        "{\n" +
        "    [Fact]\n" +
        "    public void Rejects_over_limit() { }\n" +
        "\n" +
        "    [Fact]\n" +
        "    public void Accepts_at_limit() { }\n" +
        "}\n";

    internal const string RejectsFailure = "Failed LimitTests.Rejects_over_limit [5 ms]";
    internal static readonly TestFileText Frozen = new("tests/LimitTests.cs", LimitTestsText);
    internal static readonly TestFileText[] FrozenFiles = [Frozen];

    internal static TestRulingDue Due(string? output = RejectsFailure, bool testFirstOn = true, bool ordinary = true, bool hasFrozen = true,
        bool disputed = true, int rulings = 0, int asks = 0, IReadOnlyList<TestFileText>? frozen = null) =>
        TestDispute.Evaluate(new TestDisputeState(testFirstOn, ordinary, hasFrozen, disputed, new RulingTally(rulings, asks)), output, frozen ?? FrozenFiles);

    internal static TestFileText Limit(string text) => new("tests/LimitTests.cs", text);

    internal static string Numbered(int count) => string.Concat(Enumerable.Range(1, count).Select(number => "// line " + number + "\n"));

    // A long test file: the test under dispute, then comment lines that a correction may or may not remove.
    internal static string LongTest(int comments) =>
        "public class LimitTests\n{\n    [Fact]\n    public void Rejects_over_limit() { }\n" + Numbered(comments) + "}\n";

    internal static TestFileText BigFrozenFile()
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
