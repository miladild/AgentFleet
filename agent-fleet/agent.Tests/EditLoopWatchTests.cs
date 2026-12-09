namespace AgentFleet.Tests;

/// <summary>
/// A model that edits and reruns its tests, and gets the very same failing tests back each time, is told so on the second run and
/// has its round ended on the third (with the default of three). A rerun with no edit, a pass, a different set of failing tests and
/// results that are not about the work are handled as the watch's comment describes.
/// </summary>
public sealed class EditLoopWatchTests
{
    private const string OneFailing = "Exit code: 1\n--- stdout ---\n✖ rejects zero (1.2ms)\nℹ tests 3\nℹ fail 1\n";
    private const string TwoFailing = "Exit code: 1\n--- stdout ---\n✖ rejects zero (1.2ms)\n✖ rejects negative (0.8ms)\nℹ tests 3\nℹ fail 2\n";
    private const string OtherFailing = "Exit code: 1\n--- stdout ---\n✖ accepts one (1.2ms)\nℹ tests 3\nℹ fail 1\n";

    // A node test run whose test throws a ReferenceError: the shape of a real edit loop on a missing import.
    private const string NodeReferenceError = """
        Exit code: 1
        --- stdout ---
        ▶ health alerts
          ✖ store with history entry (2.1ms)
            ReferenceError: mkdirSync is not defined
                at Object.<anonymous> (test/health-alerts.test.ts:14:5)
        ✖ health alerts (3.0ms)
        ℹ tests 4
        ℹ pass 3
        ℹ fail 1
        """;

    private static EditLoopDecision Run(EditLoopWatch watch, string output, OutcomeClass outcome = OutcomeClass.TestFailure) =>
        watch.Observe("run_command", true, outcome, output);

    private static void Edit(EditLoopWatch watch) => watch.Observe("edit_file", true, null, null);

    [Fact]
    public void The_same_failing_tests_after_edits_give_nothing_then_a_note_then_a_stop()
    {
        var watch = new EditLoopWatch(3);

        Assert.Equal(EditLoopAction.None, Run(watch, OneFailing).Action);
        Edit(watch);
        EditLoopDecision second = Run(watch, OneFailing);
        Assert.Equal(EditLoopAction.Note, second.Action);
        Assert.Equal(2, second.Repeats);
        Assert.Contains("rejects zero", second.Note, StringComparison.Ordinal);
        Assert.DoesNotContain("round ends here", second.Note, StringComparison.Ordinal);
        Edit(watch);
        EditLoopDecision third = Run(watch, OneFailing);
        Assert.Equal(EditLoopAction.Stop, third.Action);
        Assert.Equal(3, third.Repeats);
        Assert.Equal(["rejects zero"], third.Names);
        Assert.Contains("This round ends here; the next round starts a new conversation", third.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rerun_with_no_edit_in_between_is_neither_counted_nor_reset()
    {
        var watch = new EditLoopWatch(3);
        Run(watch, OneFailing);
        Edit(watch);
        Run(watch, OneFailing);

        Assert.Equal(EditLoopAction.None, Run(watch, OneFailing).Action);
        Assert.Equal(EditLoopAction.None, Run(watch, OneFailing).Action);
        Edit(watch);
        Assert.Equal(EditLoopAction.Stop, Run(watch, OneFailing).Action);
    }

    [Fact]
    public void An_edit_that_failed_does_not_count_as_an_edit()
    {
        var watch = new EditLoopWatch(3);
        Run(watch, OneFailing);
        watch.Observe("edit_file", false, null, null);

        Assert.Equal(EditLoopAction.None, Run(watch, OneFailing).Action);
    }

    [Fact]
    public void Fewer_failing_tests_start_the_count_again()
    {
        var watch = new EditLoopWatch(3);
        Run(watch, TwoFailing);
        Edit(watch);
        Run(watch, TwoFailing);
        Edit(watch);

        EditLoopDecision fewer = Run(watch, OneFailing);

        Assert.Equal(EditLoopAction.None, fewer.Action);
        Assert.Equal(1, fewer.Repeats);
    }

    [Fact]
    public void A_different_set_of_failing_tests_starts_the_count_again_at_one()
    {
        var watch = new EditLoopWatch(3);
        Run(watch, OneFailing);
        Edit(watch);
        Run(watch, OneFailing);
        Edit(watch);

        Assert.Equal(1, Run(watch, OtherFailing).Repeats);
        Edit(watch);
        Assert.Equal(EditLoopAction.Note, Run(watch, OtherFailing).Action);
    }

    [Fact]
    public void A_pass_clears_the_count()
    {
        var watch = new EditLoopWatch(3);
        Run(watch, OneFailing);
        Edit(watch);
        Run(watch, OneFailing);
        Edit(watch);

        Assert.Equal(EditLoopAction.None, Run(watch, "Exit code: 0\n--- stdout ---\nℹ pass 3", OutcomeClass.Pass).Action);
        Edit(watch);
        Assert.Equal(1, Run(watch, OneFailing).Repeats);
    }

    [Theory]
    [InlineData("TimeLimit")]
    [InlineData("Crash")]
    [InlineData("OpenHandle")]
    [InlineData("OtherError")]
    public void Infrastructure_results_and_other_errors_are_ignored(string outcomeName)
    {
        OutcomeClass outcome = Enum.Parse<OutcomeClass>(outcomeName);
        var watch = new EditLoopWatch(3);
        Run(watch, OneFailing);
        Edit(watch);
        Run(watch, OneFailing);
        Edit(watch);

        Assert.Equal(EditLoopAction.None, Run(watch, OneFailing, outcome).Action);
        // The ignored run neither counted nor reset: the edit before it still stands for the next real run.
        Assert.Equal(EditLoopAction.Stop, Run(watch, OneFailing).Action);
    }

    [Fact]
    public void Output_with_only_compiler_codes_is_not_counted()
    {
        const string compile = "Exit code: 1\n--- stdout ---\nsrc/a.cs(3,1): error CS0246: The type or namespace name 'Foo' could not be found";
        var watch = new EditLoopWatch(2);

        for (int run = 0; run < 4; run++)
        {
            Assert.Equal(EditLoopAction.None, Run(watch, compile, OutcomeClass.CompileError).Action);
            Edit(watch);
        }
    }

    [Fact]
    public void Output_that_names_no_failing_test_is_not_counted()
    {
        const string unnamed = "Exit code: 1\n--- stderr ---\nsomething went wrong somewhere";
        var watch = new EditLoopWatch(2);

        for (int run = 0; run < 4; run++)
        {
            Assert.Equal(EditLoopAction.None, Run(watch, unnamed).Action);
            Edit(watch);
        }
    }

    [Theory]
    [InlineData("TestFailure")]
    [InlineData("CompileError")]
    public void A_node_run_with_a_reference_error_under_a_failing_test_is_counted_by_the_test_name(string outcomeName)
    {
        OutcomeClass outcome = Enum.Parse<OutcomeClass>(outcomeName);
        var watch = new EditLoopWatch(3);
        Run(watch, NodeReferenceError, outcome);
        Edit(watch);
        Run(watch, NodeReferenceError, outcome);
        Edit(watch);

        EditLoopDecision third = Run(watch, NodeReferenceError, outcome);

        Assert.Equal(EditLoopAction.Stop, third.Action);
        Assert.Contains("store with history entry", third.Names);
    }

    [Fact]
    public void A_vitest_failure_is_counted_by_its_test_name()
    {
        const string vitest = "Exit code: 1\n--- stdout ---\n FAIL  test/limits.test.ts > limits > rejects zero\nAssertionError: expected true to be false\n Test Files  1 failed (1)\n";
        var watch = new EditLoopWatch(2);
        Run(watch, vitest);
        Edit(watch);

        EditLoopDecision second = Run(watch, vitest);

        Assert.Equal(EditLoopAction.Stop, second.Action);
        Assert.Contains(second.Names, name => name.Contains("rejects zero", StringComparison.Ordinal));
    }

    [Fact]
    public void A_dotnet_test_failure_is_counted_by_its_test_name()
    {
        const string dotnet = "Exit code: 1\n--- stdout ---\n  Failed Limits.RejectsZero [12 ms]\n  Error Message:\n   Assert.False() Failure\nFailed! - Failed: 1, Passed: 2, Skipped: 0, Total: 3";
        var watch = new EditLoopWatch(2);
        Run(watch, dotnet);
        Edit(watch);

        Assert.Equal(EditLoopAction.Stop, Run(watch, dotnet).Action);
    }

    [Fact]
    public void With_two_runs_there_is_no_note_and_the_second_run_stops()
    {
        var watch = new EditLoopWatch(2);
        Assert.Equal(EditLoopAction.None, Run(watch, OneFailing).Action);
        Edit(watch);

        Assert.Equal(EditLoopAction.Stop, Run(watch, OneFailing).Action);
    }

    [Fact]
    public void A_watch_set_to_zero_never_acts()
    {
        var watch = new EditLoopWatch(0);

        for (int run = 0; run < 6; run++)
        {
            Assert.Equal(EditLoopAction.None, Run(watch, OneFailing).Action);
            Edit(watch);
        }
    }

    [Fact]
    public void Calls_that_are_not_test_runs_are_ignored()
    {
        var watch = new EditLoopWatch(2);
        Run(watch, OneFailing);
        watch.Observe("read_file", true, null, null);
        watch.Observe("run_command", true, null, "Exit code: 1\nbuild failed");
        Edit(watch);

        Assert.Equal(EditLoopAction.Stop, Run(watch, OneFailing).Action);
    }
}
