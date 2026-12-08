namespace AgentFleet.Tests;

/// <summary>Whether a test correction helped, judged by the set of failing items before and after, also when the check was killed.</summary>
public sealed partial class TestDisputeTestsCorrectionUndo : TestDisputeTestBase
{
    private static readonly string[] ThreeFailing = ["alpha test", "beta test", "gamma test"];

    private const string KilledHeader = "Error: command exceeded the 120s timeout and was killed.\n--- partial stdout ---\n";

    private static string Spec(params string[] lines) => string.Join('\n', lines) + "\n";

    [Fact]
    public void A_killed_check_that_shows_two_of_three_failures_fixed_keeps_the_correction()
    {
        string output = KilledHeader + Spec("  ✔ alpha test (1.2ms)", "  ✔ beta test (0.9ms)", "  ✖ gamma test (1.1ms)");

        Assert.Null(TestRulingCoordinator.CorrectionUndoReason(output, ThreeFailing));
    }

    [Fact]
    public void A_killed_check_that_names_none_of_the_earlier_failures_is_put_back()
    {
        string output = KilledHeader + Spec("  ✔ other test (1.2ms)");

        Assert.NotNull(TestRulingCoordinator.CorrectionUndoReason(output, ThreeFailing));
    }

    [Fact]
    public void A_correction_that_adds_a_new_failure_is_put_back_even_when_it_fixes_another()
    {
        string output = Spec("  ✔ alpha test (1.2ms)", "  ✖ beta test (0.9ms)", "  ✖ gamma test (1.1ms)", "  ✖ delta test (1.0ms)");

        string? reason = TestRulingCoordinator.CorrectionUndoReason(output, ThreeFailing);

        Assert.NotNull(reason);
        Assert.Contains("delta test", reason);
    }

    [Fact]
    public void A_killed_check_that_adds_a_new_failure_is_put_back()
    {
        string output = KilledHeader + Spec("  ✔ alpha test (1.2ms)", "  ✔ beta test (0.9ms)", "  ✖ delta test (1.0ms)");

        Assert.NotNull(TestRulingCoordinator.CorrectionUndoReason(output, ThreeFailing));
    }

    [Fact]
    public void A_correction_that_leaves_the_same_failures_is_put_back()
    {
        string output = Spec("  ✖ alpha test (1.2ms)", "  ✖ beta test (0.9ms)", "  ✖ gamma test (1.1ms)");

        Assert.NotNull(TestRulingCoordinator.CorrectionUndoReason(output, ThreeFailing));
    }

    [Fact]
    public void A_killed_check_that_leaves_the_same_failures_is_put_back()
    {
        string output = KilledHeader + Spec("  ✖ alpha test (1.2ms)", "  ✖ beta test (0.9ms)", "  ✖ gamma test (1.1ms)");

        Assert.NotNull(TestRulingCoordinator.CorrectionUndoReason(output, ThreeFailing));
    }

    [Fact]
    public void A_correction_that_removes_some_failures_and_adds_none_is_kept()
    {
        string output = Spec("  ✔ alpha test (1.2ms)", "  ✔ beta test (0.9ms)", "  ✖ gamma test (1.1ms)");

        Assert.Null(TestRulingCoordinator.CorrectionUndoReason(output, ThreeFailing));
    }

    [Fact]
    public void A_check_that_fails_with_no_readable_failing_item_is_put_back()
    {
        Assert.NotNull(TestRulingCoordinator.CorrectionUndoReason("Error: Cannot find module 'x'", ThreeFailing));
    }

    [Fact]
    public void A_plain_node_test_command_gets_the_force_exit_and_timeout_flags_after_test()
    {
        Assert.Equal("node --import tsx --test --test-force-exit --test-timeout=10000 test/a.test.ts",
            TestRulingCoordinator.CorrectionCheckCommand("node --import tsx --test test/a.test.ts"));
        Assert.Equal("node --test --test-force-exit --test-timeout=10000",
            TestRulingCoordinator.CorrectionCheckCommand("node --test"));
    }

    [Fact]
    public void A_command_that_sets_a_limit_or_is_not_a_node_test_command_is_run_as_it_is()
    {
        Assert.Equal("node --test --test-timeout=5000 a.test.js", TestRulingCoordinator.CorrectionCheckCommand("node --test --test-timeout=5000 a.test.js"));
        Assert.Equal("dotnet test", TestRulingCoordinator.CorrectionCheckCommand("dotnet test"));
        Assert.Equal("npm test", TestRulingCoordinator.CorrectionCheckCommand("npm test"));
        Assert.Equal("node b.js && npm run lint", TestRulingCoordinator.CorrectionCheckCommand("node b.js && npm run lint"));
    }
}
