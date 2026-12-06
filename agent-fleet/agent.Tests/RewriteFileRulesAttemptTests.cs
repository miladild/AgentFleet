namespace AgentFleet.Tests;

/// <summary>The rewrite stage's early-end rules count rounds across the attempts of one step.</summary>
public sealed class RewriteFileRulesAttemptTests
{
    private const string Unchanged = RewriteFileRules.NothingWrittenText + " a.ts (Unchanged: same text)";
    private const string Written = "Rewrote a.ts";

    private static PlanRunEvent Rewrite(int attempt, string detail) =>
        new(DateTimeOffset.UtcNow, 1, attempt, ModelAttemptRunner.FileRewriteEvent, null, null, detail);

    private static PlanRunEvent Verdict(int attempt, string signature) =>
        new(DateTimeOffset.UtcNow, 1, attempt, RunEventKind.RoundClassified, null, null, string.Empty,
            FailureClass: "Failed", FailureSignature: signature, Rung: RepairLadder.FreshRung, Round: 1);

    [Fact]
    public void One_unchanged_round_ends_the_stage()
    {
        PlanRunEvent[] events = [Rewrite(2, Unchanged)];

        Assert.Equal(1, RewriteFileRules.UnchangedInWindow(events));
        Assert.Equal("it gave a file back unchanged", RewriteFileRules.EarlyEndReason(events));
    }

    [Fact]
    public void An_unchanged_round_of_an_earlier_attempt_still_ends_the_stage_after_a_written_round()
    {
        PlanRunEvent[] events = [Rewrite(2, Unchanged), Rewrite(3, Written)];

        Assert.Equal(1, RewriteFileRules.UnchangedInWindow(events));
        Assert.NotNull(RewriteFileRules.EarlyEndReason(events));
    }

    [Fact]
    public void A_written_round_alone_does_not_end_the_stage()
    {
        PlanRunEvent[] events = [Rewrite(2, Written)];

        Assert.Equal(0, RewriteFileRules.UnchangedInWindow(events));
        Assert.Null(RewriteFileRules.EarlyEndReason(events));
    }

    [Fact]
    public void The_same_failure_after_two_written_rounds_in_consecutive_attempts_ends_the_stage()
    {
        PlanRunEvent[] events = [Rewrite(2, Written), Verdict(2, "sig"), Rewrite(3, Written), Verdict(3, "sig")];

        Assert.True(RewriteFileRules.SameFailureTwice(events));
        Assert.NotNull(RewriteFileRules.EarlyEndReason(events));
    }

    [Fact]
    public void A_round_that_wrote_nothing_between_two_rounds_stops_them_counting_as_a_same_failure_pair()
    {
        PlanRunEvent[] events = [Rewrite(2, Written), Verdict(2, "sig"), Rewrite(3, "The reply held no whole file."), Verdict(3, "sig")];

        Assert.False(RewriteFileRules.SameFailureTwice(events));
    }

    [Fact]
    public void A_different_failure_after_the_second_attempt_round_does_not_end_the_stage()
    {
        PlanRunEvent[] events = [Rewrite(2, Written), Verdict(2, "one"), Rewrite(3, Written), Verdict(3, "two")];

        Assert.False(RewriteFileRules.SameFailureTwice(events));
    }
}
