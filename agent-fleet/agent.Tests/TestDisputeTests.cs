namespace AgentFleet.Tests;

// The pure rules of a dispute: when a ruling is due, how a ruler's reply is read, and what a correction may change.
public sealed partial class TestDisputeTestsRules : TestDisputeTestBase
{
    [Fact]
    public void A_step_may_ask_the_ruler_at_most_twice_without_a_usable_answer()
    {
        Assert.True(Due(asks: 1).Due);

        TestRulingDue due = Due(asks: 2);

        Assert.False(due.Due);
        Assert.Equal("too-many-asks", due.Reason);
    }

    [Fact]
    public void A_ruling_is_due_when_every_condition_holds()
    {
        TestRulingDue due = Due();

        Assert.True(due.Due);
        Assert.Equal("due", due.Reason);
    }

    [Fact]
    public void The_setting_off_never_rules()
    {
        TestRulingDue due = Due(testFirstOn: false);

        Assert.False(due.Due);
        Assert.Equal("off", due.Reason);
    }

    [Fact]
    public void A_tests_step_is_not_ruled_on()
    {
        TestRulingDue due = Due(ordinary: false);

        Assert.False(due.Due);
        Assert.Equal("not-ordinary", due.Reason);
    }

    [Fact]
    public void A_plan_without_frozen_files_is_not_ruled_on()
    {
        TestRulingDue due = Due(hasFrozen: false, frozen: []);

        Assert.False(due.Due);
        Assert.Equal("no-frozen-files", due.Reason);
    }

    [Fact]
    public void No_dispute_means_no_ruling()
    {
        TestRulingDue due = Due(disputed: false);

        Assert.False(due.Due);
        Assert.Equal("no-dispute", due.Reason);
    }

    [Fact]
    public void A_second_ruling_for_the_same_step_is_not_due()
    {
        TestRulingDue due = Due(rulings: 1);

        Assert.False(due.Due);
        Assert.Equal("already-ruled", due.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Without_failing_items_there_is_nothing_to_rule_on(string? output)
    {
        TestRulingDue due = Due(output: output);

        Assert.False(due.Due);
        Assert.Equal("no-failing-items", due.Reason);
    }

    [Fact]
    public void A_build_error_is_the_code_fault_and_not_ruled_on()
    {
        TestRulingDue due = Due(output: "src/limit.cs(3,5): error CS1002: ; expected\n" + RejectsFailure);

        Assert.False(due.Due);
        Assert.Equal("build-error", due.Reason);
    }

    [Fact]
    public void One_failure_outside_the_frozen_tests_makes_the_ruling_not_due()
    {
        TestRulingDue due = Due(output: RejectsFailure + "\nFailed NewTests.Brand_new_case [3 ms]");

        Assert.False(due.Due);
        Assert.Equal("not-a-frozen-test", due.Reason);
    }

    [Fact]
    public void Unreadable_output_that_names_no_frozen_test_is_not_ruled_on()
    {
        TestRulingDue due = Due(output: "something went wrong somewhere");

        Assert.False(due.Due);
        Assert.Equal("no-failing-items", due.Reason);
    }

    [Fact]
    public void Names_are_matched_without_regard_to_case_punctuation_or_spaces()
    {
        TestRulingDue due = Due(output: "FAILED limittests.rejects over limit");

        Assert.True(due.Due);
    }

    [Fact]
    public void A_failing_test_the_step_added_is_not_a_frozen_test_when_its_name_only_contains_one()
    {
        TestFileText frozen = new("tests/LimitTests.cs", "public class LimitTests\n{\n    [Fact]\n    public void Rejects_zero() { }\n}\n");

        TestRulingDue due = Due(output: "Failed LimitTests.Rejects_zero_negative [5 ms]", frozen: [frozen]);

        Assert.False(due.Due);
        Assert.Equal("not-a-frozen-test", due.Reason);
    }

    // The shared signature keeps 40 names in sorted order, so the five names of the step's own work sort after the frozen ones
    // and would be cut off there; the dispute must still see them.
    [Fact]
    public void Forty_failing_frozen_tests_and_five_of_the_steps_own_are_not_ruled_on()
    {
        string output = string.Concat(Enumerable.Range(0, 40).Select(index => $"Failed BigTests.Frozen_case_{index:00} [1 ms]\n")) +
            string.Concat(Enumerable.Range(1, 5).Select(index => $"Failed OwnTests.Own_failure_{index} [1 ms]\n"));

        TestRulingDue due = Due(output: output, frozen: [BigFrozenFile()]);

        Assert.False(due.Due);
        Assert.Equal("not-a-frozen-test", due.Reason);
    }

    [Fact]
    public void Forty_failing_frozen_tests_alone_are_ruled_on()
    {
        string output = string.Concat(Enumerable.Range(0, 40).Select(index => $"Failed BigTests.Frozen_case_{index:00} [1 ms]\n"));

        Assert.True(Due(output: output, frozen: [BigFrozenFile()]).Due);
    }
}
