namespace AgentFleet.Tests;

public sealed partial class TestDisputeTestsNames : TestDisputeTestBase
{
    [Theory]
    [InlineData("LimitTests.Rejects_over_limit", "Rejects_over_limit", true)]
    [InlineData("rejects over limit", "Rejects_over_limit", true)]
    [InlineData("Accepts_at_limit", "Rejects_over_limit", false)]
    [InlineData("Rejects_over_limit_twice", "Rejects_over_limit", false)]
    [InlineData("Anything", "--", false)]
    [InlineData("", "Rejects_over_limit", false)]
    public void An_item_matches_a_test_name_when_it_equals_or_contains_it(string item, string name, bool expected)
    {
        Assert.Equal(expected, TestDispute.Matches(item, name));
    }

    [Theory]
    [InlineData("LimitTests.Rejects_zero_negative", "Rejects_zero", false)]
    [InlineData("Limits.rejects_zero(value: 0)", "rejects_zero", true)]
    [InlineData("Limits.rejects_zero [1 ms]", "rejects_zero", true)]
    [InlineData("suite > rejects zero", "rejects zero", true)]
    [InlineData("tests/test_limit.py::test_rejects_zero - AssertionError: 1 != 0", "test_rejects_zero", true)]
    [InlineData("Tests.Größe_prüfen [2 ms]", "Größe_prüfen", true)]
    [InlineData("Tests.Größe_prüfen_extra", "Größe_prüfen", false)]
    public void A_name_matches_only_as_the_last_part_of_an_item(string item, string name, bool expected)
    {
        Assert.Equal(expected, TestDispute.Matches(item, name));
    }

    [Theory]
    [InlineData("test_fail.py::test_subtracts - assert 3 == -1", "test_subtracts", true)]
    [InlineData("test_fail.py::test_table[2-2-5] - assert 4 == 5", "test_table", true)]
    [InlineData("subtracts <time>", "subtracts", true)]
    [InlineData("vfail.test.mjs > math > subtracts", "subtracts", true)]
    [InlineData("math › subtracts", "subtracts", true)]
    [InlineData("test_fail.py::test_subtracts - assert 3 == -1", "test_adds", false)]
    public void The_failing_line_shapes_of_each_runner_match_their_test_name(string item, string name, bool expected)
    {
        Assert.Equal(expected, TestDispute.Matches(item, name));
    }
}
