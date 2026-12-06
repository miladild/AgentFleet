namespace AgentFleet.Tests;

/// <summary>
/// The rewrite rung ended early by its rules: a file given back unchanged in two of the last four rounds (not only two in a row),
/// the same failure after two rounds in a row, and the reason in the run log and in the park text.
/// </summary>
public sealed partial class PlanRunnerTests
{
    private const string EndedEarlyKind = "rewrite-ended-early";

    private static PlanRunEvent EarlyEndOf(PlanRecord plan) => Assert.Single(plan.Events!, runEvent => runEvent.Kind == EndedEarlyKind);

    [Fact]
    public async Task Alternating_changed_and_unchanged_replies_end_the_stage_after_the_second_unchanged_one()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        // Round 1 writes a new text, round 2 gives it back, round 3 writes another, round 4 gives it back: two unchanged in the last four.
        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(round => round switch
        {
            1 => Listed(name, "wrong one"),
            2 => Listed(name, "wrong one"),
            3 => Listed(name, "wrong two"),
            4 => Listed(name, "wrong two"),
            _ => Listed(name, "fixed")
        }, failureChanges: true);

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(4, RewritePrompts(agent));
        Assert.Contains("gave a file back unchanged in 2 of its last 4 rounds", EarlyEndOf(after).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_same_failure_after_two_rewrite_rounds_in_a_row_ends_the_stage()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        // Each reply is a new text, but the check prints the same failure after both.
        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(round => round <= 2 ? Listed(name, $"wrong {round}") : Listed(name, "fixed"));

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(2, RewritePrompts(agent));
        Assert.Contains("2 rounds in a row left the check failing with the same failure", EarlyEndOf(after).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_reason_for_ending_early_is_in_the_events_and_in_the_park_text()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        (PlanRecord after, _) = await StuckOnSmallWorker(_ => Listed(name, "OLD-CONTENT"));

        Assert.StartsWith("The whole-file rewrite stage ended early: it gave a file back unchanged in 2 of its last 4 rounds", EarlyEndOf(after).Detail, StringComparison.Ordinal);
        PlanRunEvent parked = Assert.Single(after.Events!, runEvent => runEvent.Kind == "step-parked");
        Assert.Contains("every rung of the repair ladder had its rounds.", parked.Detail, StringComparison.Ordinal);
        Assert.Contains("The whole-file rewrite stage ended early: it gave a file back unchanged in 2 of its last 4 rounds", parked.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_stage_that_used_all_its_rounds_says_nothing_about_ending_early()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");

        (PlanRecord after, _) = await StuckOnSmallWorker(_ => "I do not know.");

        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == EndedEarlyKind);
        PlanRunEvent parked = Assert.Single(after.Events!, runEvent => runEvent.Kind == "step-parked");
        Assert.DoesNotContain("ended early", parked.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unchanged_reply_after_a_written_one_with_the_same_failure_does_not_end_the_stage_by_the_same_failure_rule()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");
        string name = Path.GetFileName(SourceFile);

        // Round 1 writes a new text and round 2 gives it back; the check prints the same failure both times. Only one round in the
        // window is unchanged, so the stage goes on to round 3, whose reply fixes the file.
        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(round => round switch
        {
            1 => Listed(name, "wrong one"),
            2 => Listed(name, "wrong one"),
            _ => Listed(name, "fixed")
        });

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(3, RewritePrompts(agent));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == EndedEarlyKind);
    }

    [Fact]
    public async Task A_reply_with_no_file_at_all_still_gets_all_its_rounds()
    {
        File.WriteAllText(SourceFile, "OLD-CONTENT");

        (PlanRecord after, FakeStepAgent agent) = await StuckOnSmallWorker(_ => "I do not know.");

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(new HarnessOptions().RewriteRounds, RewritePrompts(agent));
    }

    [Fact]
    public void The_rewrite_stage_defaults_to_six_rounds()
    {
        Assert.Equal(6, new HarnessOptions().RewriteRounds);
        Assert.Equal(6, HarnessOptions.FromSettings(_ => null).RewriteRounds);
        Assert.Equal(20, HarnessOptions.FromSettings(name => name == "FLEET_HARNESS_REWRITE_ROUNDS" ? "20" : null).RewriteRounds);
        Assert.Equal(6, HarnessOptions.FromSettings(name => name == "FLEET_HARNESS_REWRITE_ROUNDS" ? "99" : null).RewriteRounds);
    }
}
