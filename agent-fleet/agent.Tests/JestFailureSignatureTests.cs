namespace AgentFleet.Tests;

/// <summary>
/// jest output names its failing tests in "● suite › test" block headers and in "✕ test (n ms)" lines. Both give the same names on
/// every rerun, whatever the durations and colours, so the repeat guards and the edit-loop watch work for jest projects too.
/// </summary>
public sealed class JestFailureSignatureTests
{
    private const string OneAssertion = """
        Exit code: 1
        --- stderr ---
        FAIL test/slug.test.ts
          slug
            ✕ rejects empty input (4 ms)
            ✓ lowercases words (1 ms)

          ● slug › rejects empty input

            expect(received).toThrow()

            Received function did not throw

              12 |   expect(() => slug("")).toThrow();

        Tests:       1 failed, 1 passed, 2 total
        Time:        1.532 s
        """;

    private const string TwoFailures = """
        Exit code: 1
        --- stderr ---
        FAIL test/slug.test.ts
          ● slug › rejects empty input

            expect(received).toThrow()

          ● slug › trims dashes

            expect(received).toBe(expected)

            Expected: "a-b"
            Received: "-a-b-"

        Tests:       2 failed, 1 passed, 3 total
        Time:        2.01 s
        """;

    private const string SuiteDidNotRun = """
        Exit code: 1
        --- stderr ---
        FAIL test/slug.test.ts
          ● Test suite failed to run

            Cannot find module '../src/slug' from 'test/slug.test.ts'

        Tests:       0 total
        """;

    [Fact]
    public void A_failing_assertion_is_named_by_its_block_header()
    {
        FailureFingerprint signature = PlanFailure.FailureSignature(OneAssertion);

        Assert.Equal(["slug › rejects empty input"], signature.Items);
        Assert.Equal(1, signature.Size);
    }

    [Fact]
    public void Two_failures_are_both_named_and_the_bare_file_line_is_not()
    {
        FailureFingerprint signature = PlanFailure.FailureSignature(TwoFailures);

        Assert.Equal(["slug › rejects empty input", "slug › trims dashes"], signature.Items);
    }

    [Fact]
    public void Names_do_not_change_with_durations_or_colours()
    {
        string coloured = OneAssertion.Replace("✕ rejects empty input (4 ms)", "\u001b[31m✕\u001b[39m \u001b[2mrejects empty input (97 ms)\u001b[22m")
            .Replace("● slug › rejects empty input", "\u001b[1m\u001b[31m  ● \u001b[39m\u001b[22m\u001b[1mslug › rejects empty input\u001b[22m");

        Assert.Equal(PlanFailure.FailureSignature(OneAssertion).Value, PlanFailure.FailureSignature(coloured).Value);
        Assert.Equal(["slug › rejects empty input"], PlanFailure.FailureSignature(coloured).Items);
    }

    [Fact]
    public void A_verbose_line_alone_names_the_test_and_is_not_counted_again_beside_its_block()
    {
        const string verboseOnly = "Exit code: 1\n  ✕ rejects empty input (4 ms)\n  ✕ trims dashes\nTests: 2 failed, 3 total\n";

        Assert.Equal(["rejects empty input", "trims dashes"], PlanFailure.FailureSignature(verboseOnly).Items);
        Assert.Single(PlanFailure.FailureSignature(OneAssertion).Items);
    }

    [Fact]
    public void A_suite_that_failed_to_run_names_no_test()
    {
        FailureFingerprint signature = PlanFailure.FailureSignature(SuiteDidNotRun);

        Assert.Empty(signature.Items);
        Assert.StartsWith("sha256:", signature.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void A_passing_run_names_nothing()
    {
        const string passing = "Exit code: 0\nPASS test/slug.test.ts\n  ✓ rejects empty input (3 ms)\nTests:       2 passed, 2 total\n";

        Assert.Empty(PlanFailure.FailureSignature(passing).Items);
    }

    [Fact]
    public void An_assertion_that_quotes_a_syntax_error_is_not_a_build_error_but_a_suite_that_did_not_run_is()
    {
        const string quoting = "Exit code: 1\nFAIL test/json.test.ts\n  ● json › rejects corrupt files\n\n    Received: \"SyntaxError: Unexpected token o in JSON\"\n\n      at Object.<anonymous> (test/json.test.ts:9:5)\n\nTests:       1 failed, 1 passed, 2 total\n";
        const string namedWithError = "Exit code: 1\n  ● parser › reports a SyntaxError (3 ms)\n\n    boom\n\nTests:       1 failed, 1 total\n";
        const string notRun = "Exit code: 1\nFAIL test/json.test.ts\n  ● Test suite failed to run\n\n    SyntaxError: Unexpected token (3:5)\n\nTests:       0 total\n";

        Assert.False(PlanFailure.BuildBroken(quoting));
        Assert.False(PlanFailure.BuildBroken(namedWithError));
        Assert.True(PlanFailure.BuildBroken(notRun));
        Assert.NotEqual(FailureClass.CheckDefect, PlanFailure.Classify(null, quoting, []));
    }

    [Fact]
    public void A_jest_edit_loop_trips_the_watch_at_the_third_identical_result()
    {
        var watch = new EditLoopWatch(3);

        EditLoopDecision first = watch.Observe("run_command", true, OutcomeClass.TestFailure, OneAssertion);
        watch.Observe("edit_file", true, null, null);
        EditLoopDecision second = watch.Observe("run_command", true, OutcomeClass.TestFailure, OneAssertion.Replace("4 ms", "9 ms").Replace("1.532 s", "1.9 s"));
        watch.Observe("edit_file", true, null, null);
        EditLoopDecision third = watch.Observe("run_command", true, OutcomeClass.TestFailure, OneAssertion);

        Assert.Equal(EditLoopAction.None, first.Action);
        Assert.Equal(EditLoopAction.Note, second.Action);
        Assert.Equal(EditLoopAction.Stop, third.Action);
        Assert.Equal(["slug › rejects empty input"], third.Names);
    }
}
