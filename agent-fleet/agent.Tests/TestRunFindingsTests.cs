namespace AgentFleet.Tests;

public sealed class TestRunFindingsTests
{
    [Fact]
    public void The_failure_summary_header_is_not_a_test()
    {
        const string output = "✔ adds (1 ms)\n✖ subtracts (2 ms)\n\n✖ failing tests:\n\n✖ subtracts (2 ms)\n";

        IReadOnlyList<TestRunLine> lines = TestRunFindings.Lines(output);

        Assert.DoesNotContain(lines, line => line.Name.StartsWith("failing tests", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(["adds", "subtracts"], lines.Select(line => line.Name));
    }

    [Fact]
    public void Tests_come_back_in_the_order_they_first_appeared()
    {
        string output = string.Join('\n', Enumerable.Range(0, 40).Select(number => $"✔ test {number:D2} (1 ms)")) + "\n✖ test 05 (9 ms)\n";

        IReadOnlyList<TestRunLine> lines = TestRunFindings.Lines(output, "✔ extra (1 ms)");

        Assert.Equal(Enumerable.Range(0, 40).Select(number => $"test {number:D2}").Append("extra"), lines.Select(line => line.Name));
        Assert.True(lines[5].Failed);
        Assert.Equal(9, lines[5].Milliseconds);
    }
}
