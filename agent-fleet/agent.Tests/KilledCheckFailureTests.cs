namespace AgentFleet.Tests;

/// <summary>
/// What the retry is told when a test run is killed at the time limit: the tests that failed or took long come first, and the
/// advice to fix an assertion is given only when the output shows one. A step whose check hung runs it with a per-test limit.
/// </summary>
public sealed class KilledCheckFailureTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    private const string HungHint = "The check hung: no assertion failed in the output above";

    private const string AssertionHint = "then fix the failing assertion shown above.";

    private const string HangWithOneSlowFailingTest = """
        ✔ pollOnce keeps stale quotes (4.1ms)
        ✔ pollOnce caps provider-error backoff (2.3ms)
        ✖ alerts: first poll fires nothing (20004.6ms)
        ✔ alerts: second poll fires (7.2ms)
        ℹ tests 4
        ℹ pass 3
        ℹ fail 1
        """;

    private const string HangWithAssertionAndSlowTest = """
        ✖ create an alert (3.9ms)
          AssertionError [ERR_ASSERTION]: 404 !== 201
        ✔ alerts: second poll fires (7.2ms)
        ✖ alerts: first poll fires nothing (20004.6ms)
          Error: test timed out after 20000ms
        ℹ tests 3
        """;

    private const string TestRunWithoutTestLines = """
        ℹ tests 3
        ℹ pass 2
        ℹ fail 1
        """;

    /// <summary>The slow failing test is named first, flagged as waiting for something, and no assertion is asked for.</summary>
    [Fact]
    public void A_hang_with_one_slow_failing_test_names_it_and_does_not_ask_for_an_assertion()
    {
        string failure = StepChecks.TimedOutCheckFailure(Limit, HangWithOneSlowFailingTest, null);

        Assert.Contains("Tests that failed: \"alerts: first poll fires nothing\" (20.0 s).", failure, StringComparison.Ordinal);
        Assert.Contains("waits for something that never happens: a timer, an unresolved promise, a server or socket left open", failure, StringComparison.Ordinal);
        Assert.Contains(HungHint, failure, StringComparison.Ordinal);
        Assert.DoesNotContain(AssertionHint, failure, StringComparison.Ordinal);
        Assert.True(failure.IndexOf("Tests that failed", StringComparison.Ordinal) < failure.IndexOf("--- output before it was killed ---", StringComparison.Ordinal));
    }

    /// <summary>With an assertion failure in the output the generic hint stays, and the slow test is flagged as well.</summary>
    [Fact]
    public void A_hang_with_an_assertion_failure_and_a_slow_test_keeps_the_assertion_hint_and_flags_the_slow_test()
    {
        string failure = StepChecks.TimedOutCheckFailure(Limit, HangWithAssertionAndSlowTest, null);

        Assert.Contains("\"create an alert\" (4 ms)", failure, StringComparison.Ordinal);
        Assert.Contains("Tests that took 5.0 s or more: \"alerts: first poll fires nothing\" (20.0 s).", failure, StringComparison.Ordinal);
        Assert.EndsWith(AssertionHint, failure, StringComparison.Ordinal);
        Assert.DoesNotContain(HungHint, failure, StringComparison.Ordinal);
    }

    /// <summary>An error that only reports the timeout is not an assertion: the hung hint is given.</summary>
    [Fact]
    public void A_test_that_only_timed_out_is_not_an_assertion_failure()
    {
        const string output = """
            ✖ waits for an event (10002.1ms)
              Error: test timed out after 10000ms
              failureType: 'testTimeoutFailure'
            ℹ tests 1
            """;

        string failure = StepChecks.TimedOutCheckFailure(Limit, output, null);

        Assert.Contains(HungHint, failure, StringComparison.Ordinal);
        Assert.DoesNotContain(AssertionHint, failure, StringComparison.Ordinal);
    }

    /// <summary>No per-test line: the lead says the hang is in the first test or while the file loads, and no assertion is asked for.</summary>
    [Fact]
    public void A_hang_with_no_test_lines_says_where_it_must_be()
    {
        string failure = StepChecks.TimedOutCheckFailure(Limit, TestRunWithoutTestLines, null);

        Assert.Contains("The output shows no test that finished", failure, StringComparison.Ordinal);
        Assert.Contains(HungHint, failure, StringComparison.Ordinal);
        Assert.DoesNotContain(AssertionHint, failure, StringComparison.Ordinal);
    }

    /// <summary>The line that the rerun printed with the forced exit counts too, and a test seen twice is named once.</summary>
    [Fact]
    public void A_test_printed_in_both_the_killed_run_and_the_rerun_is_named_once_with_its_longest_time()
    {
        string failure = StepChecks.TimedOutCheckFailure(Limit, "✖ slow one (12.0ms)\nℹ tests 1\n", null, "✖ slow one (20004.0ms)\nℹ tests 1\n");

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(failure, "Tests that failed: \"slow one\" \\(20\\.0 s\\)\\."));
    }

    /// <summary>The slow-test signatures reach the repair message through the table of known failures.</summary>
    [Theory]
    [InlineData("✖ waits (20004.6ms)")]
    [InlineData("  error: 'test timed out after 10000ms'")]
    [InlineData("Promise resolution is still pending but the event loop has already resolved")]
    [InlineData("  failureType: 'cancelledByParent'")]
    public void A_test_that_never_finishes_gets_the_known_hint(string output)
    {
        IReadOnlyList<string> hints = KnownFailureHints.Select(output, new Dictionary<string, int>());

        Assert.Contains(hints, hint => hint.StartsWith("A test never finishes:", StringComparison.Ordinal));
    }

    /// <summary>A fast failing test does not get the hint.</summary>
    [Fact]
    public void A_fast_failing_test_gets_no_never_finishes_hint()
    {
        Assert.DoesNotContain(KnownFailureHints.Select("✖ adds (12.3ms)\n  AssertionError: 1 !== 2", new Dictionary<string, int>()),
            hint => hint.StartsWith("A test never finishes:", StringComparison.Ordinal));
    }

    /// <summary>A plain node test command is run with the force-exit flag and a 10 s limit per test after its test flag.</summary>
    [Theory]
    [InlineData("node --import tsx --test test/x.test.ts", "node --import tsx --test --test-force-exit --test-timeout=10000 test/x.test.ts")]
    [InlineData("node --test", "node --test --test-force-exit --test-timeout=10000")]
    [InlineData("node --test --test-force-exit test/a.test.js", "node --test --test-timeout=10000 --test-force-exit test/a.test.js")]
    public void A_plain_node_test_command_gets_the_bounded_flags(string command, string expected) =>
        Assert.Equal(expected, ForcedExitCrash.BoundedCommand(command));

    /// <summary>Commands that are not a plain node test command, or already carry a per-test limit, are left alone.</summary>
    [Theory]
    [InlineData("npm test")]
    [InlineData("npm run test")]
    [InlineData("dotnet test")]
    [InlineData("cd app && node --test")]
    [InlineData("node --test | tee log.txt")]
    [InlineData("node --test --test-timeout=500 test/a.test.js")]
    [InlineData("")]
    [InlineData(null)]
    public void Other_commands_are_not_bounded(string? command) => Assert.Null(ForcedExitCrash.BoundedCommand(command));
}
