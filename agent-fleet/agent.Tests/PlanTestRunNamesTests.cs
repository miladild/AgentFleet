namespace AgentFleet.Tests;

// Which tests a check run named as passed and failed, and which of them passed in an earlier run of the same check.
public sealed class PlanTestRunNamesTests
{
    private static string Node(string[] passing, string[] failing) =>
        "Exit code: 1\n--- stdout ---\n" +
        string.Concat(passing.Select(name => $"✔ {name} (1.2ms)\n")) +
        string.Concat(failing.Select(name => $"✖ {name} (0.9ms)\n")) +
        $"ℹ tests {passing.Length + failing.Length}\nℹ suites 0\nℹ pass {passing.Length}\nℹ fail {failing.Length}\n\n✖ failing tests:\n\n" +
        string.Concat(failing.Select(name => $"test at test\\board.test.ts:1:478\n✖ {name} (0.9ms)\n  AssertionError [ERR_ASSERTION]: Expected values to be strictly equal\n"));

    private const string DotnetBefore = """
        Exit code: 1
          Failed Shop.Tests.CartTests.Adds_a_discount [12 ms]
          Error Message:
           Assert.Equal() Failure: Values differ
        Failed!  - Failed:     1, Passed:    40, Skipped:     0, Total:    41, Duration: 312 ms - Shop.Tests.dll (net10.0)
        """;

    private const string PytestBefore = """
        Exit code: 1
        tests/test_cart.py::test_total_raises_error_on_empty PASSED              [ 33%]
        tests/test_cart.py::test_adds_item PASSED                                [ 66%]
        tests/test_cart.py::test_discount FAILED                                 [100%]
        =========================== short test summary info ============================
        FAILED tests/test_cart.py::test_discount - AssertionError: assert 10 == 9
        ========================= 1 failed, 2 passed in 0.08s ==========================
        """;

    private static IReadOnlyList<string> Broken(string before, string now) =>
        TestRunNames.Read(now)!.BrokenSince(TestRunNames.Read(before));

    [Fact]
    public void A_node_run_tells_the_old_tests_that_broke_from_the_new_ones_that_still_fail()
    {
        string before = Node(["an unchanged price does not flash", "board has an Add button"], ["search box has visible label", "cards are focusable"]);
        string now = Node(["cards are focusable"], ["an unchanged price does not flash", "board has an Add button", "search box has visible label"]);

        Assert.Equal(["an unchanged price does not flash", "board has an Add button"], Broken(before, now));
    }

    [Fact]
    public void A_new_test_that_fails_is_not_a_broken_one()
    {
        string before = Node(["old"], ["first"]);

        Assert.Empty(Broken(before, Node(["old", "first"], ["written in this step"])));
    }

    [Fact]
    public void A_dotnet_run_that_only_counts_its_passed_tests_is_compared_when_the_same_number_ran()
    {
        string now = DotnetBefore.Replace("Adds_a_discount [12 ms]", "Removes_an_item(count: 2) [< 1 ms]");
        string more = now.Replace("Passed:    40", "Passed:    41").Replace("Total:    41", "Total:    42");

        Assert.Equal(["Shop.Tests.CartTests.Removes_an_item(count: 2)"], Broken(DotnetBefore, now));
        Assert.Empty(Broken(DotnetBefore, DotnetBefore.Replace("[12 ms]", "[< 1 ms]")));
        Assert.Empty(Broken(DotnetBefore, more));
    }

    [Fact]
    public void A_pytest_run_is_compared_by_test_whatever_error_the_failure_line_quotes()
    {
        string now = """
            Exit code: 1
            FAILED tests/test_cart.py::test_discount - AssertionError: assert 11 == 9
            FAILED tests/test_cart.py::test_adds_item - KeyError: 'price'
            ========================= 2 failed, 1 passed in 0.08s ==========================
            """;

        Assert.Contains("::test_adds_item", Assert.Single(Broken(PytestBefore, now)));
    }

    [Fact]
    public void A_jest_failure_is_matched_with_the_short_name_of_the_passed_test()
    {
        const string before = "Exit code: 1\nFAIL test/slug.test.ts\n  slug\n    ✕ trims dashes (4 ms)\n    ✓ lowercases words (1 ms)\n\n  ● slug › trims dashes\n\n    expect(received).toBe(expected)\n\nTests:       1 failed, 1 passed, 2 total\n";
        const string now = "Exit code: 1\nFAIL test/slug.test.ts\n  slug\n    ✓ trims dashes (4 ms)\n    ✕ lowercases words (1 ms)\n\n  ● slug › lowercases words\n\n    expect(received).toBe(expected)\n\nTests:       1 failed, 1 passed, 2 total\n";

        Assert.Equal(["slug › lowercases words"], Broken(before, now));
    }

    [Theory]
    [InlineData("Exit code: 1\nsomething went wrong")]
    [InlineData("Exit code: 1\nsrc/a.ts(3,5): error TS2322: Type 'string' is not assignable to type 'number'.")]
    public void An_output_without_test_results_names_no_tests(string output) => Assert.Null(TestRunNames.Read(output));

    [Fact]
    public void Failing_names_without_a_count_or_passed_tests_claim_nothing() =>
        Assert.Empty(Broken("Exit code: 1\nFAILED a", "Exit code: 1\nFAILED a\nFAILED b"));

    [Theory]
    [InlineData("✔ a corrupt file throws an Error that contains its path (4.6301ms)")]
    [InlineData("\u001b[32m✔ a failing provider gives no quote (4ms)\u001b[39m")]
    [InlineData("    ✓ reports the error (2 ms)")]
    [InlineData("  √ reports the error (2 ms)")]
    [InlineData("ok 12 - an unknown symbol does not fail the poll")]
    [InlineData("PASS test/error.test.ts (5.1 s)")]
    [InlineData("tests/test_cart.py::test_raises_error PASSED              [ 33%]")]
    [InlineData("  Passed Shop.Tests.CartTests.Shows_an_error [< 1 ms]")]
    [InlineData("--- PASS: TestErrorIsWrapped (0.00s)")]
    [InlineData("test parser::error_is_kept ... ok")]
    public void A_line_that_marks_a_passed_test_reports_no_failure(string line)
    {
        string output = $"Exit code: 1\n{line}\n✖ the one that fails (1ms)\n" + new string('x', 3000);

        Assert.StartsWith("Lines naming failures and totals:\n✖ the one that fails (1ms)\n\n", PlanCheckOutput.Shorten(output));
    }

    [Theory]
    [InlineData("Passed!  - Failed:     0, Passed:    12, Skipped:     0, Total:    12")]
    [InlineData("not ok 3 - reports the error")]
    [InlineData("ℹ pass 9")]
    [InlineData("Passed the wrong value to the error handler")]
    public void Totals_and_failures_are_not_taken_for_a_passed_test(string line) => Assert.Null(TestOutputText.PassedTestName(line));

    [Fact]
    public void The_name_of_a_passed_test_does_not_decide_what_kind_of_failure_it_was()
    {
        string output = Node(["file not found gives a 404", "a SyntaxError in the file is reported", "permission denied is shown"], ["cards are focusable"]);

        Assert.False(PlanFailure.BuildBroken(output));
        Assert.Equal(FailureClass.CodeProgress, PlanFailure.Classify(null, output, [], filesChanged: 1, editToolCalled: true));
        Assert.Equal(["cards are focusable"], PlanFailure.FailureSignature(output).Items);
    }

    [Fact]
    public void A_round_that_broke_old_tests_is_worse_than_one_with_more_failures_that_broke_none()
    {
        var brokeSome = new RoundScore(true, 3, Broken: 2);
        var brokeNone = new RoundScore(true, 4);

        Assert.True(brokeSome.IsWorseThan(brokeNone));
        Assert.False(brokeNone.IsWorseThan(brokeSome));
        Assert.True(new RoundScore(false, 1).IsWorseThan(brokeSome));
        Assert.Equal("3 failing, 2 of them passed before", brokeSome.Describe());
    }

    [Fact]
    public void A_round_that_broke_old_tests_is_charged_and_is_not_the_best_count()
    {
        PlanRunEvent Round(int round, string names, int? broken) =>
            RunEvents.ForStep(1, 1, "standard", RunEventKind.RoundClassified, "Round classified.")
                with { FailureClass = "CodeProgress", FailureSignature = names, Rung = 1, Round = round, BrokenTests = broken };
        PlanRunEvent[] events = [Round(1, "a\nb\nc", null), Round(2, "old", 1), Round(3, "a\nb", null)];

        Assert.Equal(2, RepairLadder.BestFailing(events));
        // The first and the second round are charged; the third left fewer failing than the first and broke nothing.
        Assert.Equal(2, RepairLadder.PositionFrom(events).RoundsInRung);
    }
}
