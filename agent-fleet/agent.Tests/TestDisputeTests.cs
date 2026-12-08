namespace AgentFleet.Tests;

// The pure rules of a dispute: when a disputed frozen test is suspect.
public sealed partial class TestDisputeTestsRules : TestDisputeTestBase
{
    [Fact]
    public void A_disputed_test_is_suspect_when_every_condition_holds()
    {
        DisputeReading due = Due();

        Assert.True(due.Suspect);
        Assert.Equal("suspect", due.Reason);
    }

    [Fact]
    public void The_setting_off_never_makes_a_test_suspect()
    {
        DisputeReading due = Due(testFirstOn: false);

        Assert.False(due.Suspect);
        Assert.Equal("off", due.Reason);
    }

    [Fact]
    public void A_tests_step_is_not_read()
    {
        DisputeReading due = Due(ordinary: false);

        Assert.False(due.Suspect);
        Assert.Equal("not-ordinary", due.Reason);
    }

    [Fact]
    public void A_plan_without_frozen_files_has_no_suspect_test()
    {
        DisputeReading due = Due(hasFrozen: false, frozen: []);

        Assert.False(due.Suspect);
        Assert.Equal("no-frozen-files", due.Reason);
    }

    [Fact]
    public void No_dispute_means_no_suspect_test()
    {
        DisputeReading due = Due(disputed: false);

        Assert.False(due.Suspect);
        Assert.Equal("no-dispute", due.Reason);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Without_failing_items_no_test_is_suspect(string? output)
    {
        DisputeReading due = Due(output: output);

        Assert.False(due.Suspect);
        Assert.Equal("no-failing-items", due.Reason);
    }

    [Fact]
    public void A_build_error_is_the_code_fault_and_no_test_is_suspect()
    {
        DisputeReading due = Due(output: "src/limit.cs(3,5): error CS1002: ; expected\n" + RejectsFailure);

        Assert.False(due.Suspect);
        Assert.Equal("build-error", due.Reason);
    }

    [Fact]
    public void One_failure_outside_the_frozen_tests_means_no_suspect_test()
    {
        DisputeReading due = Due(output: RejectsFailure + "\nFailed NewTests.Brand_new_case [3 ms]");

        Assert.False(due.Suspect);
        Assert.Equal("not-a-frozen-test", due.Reason);
    }

    [Fact]
    public void Unreadable_output_that_names_no_frozen_test_has_no_suspect()
    {
        DisputeReading due = Due(output: "something went wrong somewhere");

        Assert.False(due.Suspect);
        Assert.Equal("no-failing-items", due.Reason);
    }

    [Fact]
    public void Names_are_matched_without_regard_to_case_punctuation_or_spaces()
    {
        DisputeReading due = Due(output: "FAILED limittests.rejects over limit");

        Assert.True(due.Suspect);
    }

    [Fact]
    public void A_failing_test_the_step_added_is_not_a_frozen_test_when_its_name_only_contains_one()
    {
        TestFileText frozen = new("tests/LimitTests.cs", "public class LimitTests\n{\n    [Fact]\n    public void Rejects_zero() { }\n}\n");

        DisputeReading due = Due(output: "Failed LimitTests.Rejects_zero_negative [5 ms]", frozen: [frozen]);

        Assert.False(due.Suspect);
        Assert.Equal("not-a-frozen-test", due.Reason);
    }

    // The shared signature keeps 40 names in sorted order, so the five names of the step's own work sort after the frozen ones
    // and would be cut off there; the dispute must still see them.
    [Fact]
    public void Forty_failing_frozen_tests_and_five_of_the_steps_own_have_no_suspect()
    {
        string output = string.Concat(Enumerable.Range(0, 40).Select(index => $"Failed BigTests.Frozen_case_{index:00} [1 ms]\n")) +
            string.Concat(Enumerable.Range(1, 5).Select(index => $"Failed OwnTests.Own_failure_{index} [1 ms]\n"));

        DisputeReading due = Due(output: output, frozen: [BigFrozenFile()]);

        Assert.False(due.Suspect);
        Assert.Equal("not-a-frozen-test", due.Reason);
    }

    [Fact]
    public void Forty_failing_frozen_tests_alone_are_suspect()
    {
        string output = string.Concat(Enumerable.Range(0, 40).Select(index => $"Failed BigTests.Frozen_case_{index:00} [1 ms]\n"));

        Assert.True(Due(output: output, frozen: [BigFrozenFile()]).Suspect);
    }
}
