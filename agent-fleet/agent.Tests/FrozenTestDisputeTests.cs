
namespace AgentFleet.Tests;

// What a disputed frozen test reaches: the run log that gives the step its place on the repair ladder, and the retry rule for a
// suspect test.
public sealed class FrozenTestDisputeTests : PlanTestBase
{
    private static PlanRunEvent Round(int rung, int round, string signature) =>
        new(DateTimeOffset.UtcNow, 1, 1, RunEventKind.RoundClassified, "standard", "worker-a", "Round classified.", "worker-a", null,
            "CodeProgress", signature, 1, 1, 3, true, rung, round, null);

    private static PlanRunEvent Disputed() =>
        new(DateTimeOffset.UtcNow, 1, 1, RunEventKind.TestDisputed, "standard", "worker-a", "Tests: a. Reason: b.", "worker-a", null);

    [Fact]
    public void The_rounds_are_counted_as_before()
    {
        PlanRunEvent[] events = [Round(1, 1, "a\nb\nc"), Round(1, 1, "a\nb\nc")];

        Assert.Equal(new RepairPosition(1, 2, 2), RepairLadder.PositionFrom(events));
    }

    [Fact]
    public void A_dispute_does_not_give_back_any_rounds()
    {
        PlanRunEvent[] events = [Round(1, 1, "a\nb\nc"), Disputed(), Round(1, 1, "a\nb\nc")];

        Assert.Equal(new RepairPosition(1, 2, 2), RepairLadder.PositionFrom(events));
    }

    [Fact]
    public void A_test_suspect_park_is_retryable_and_the_other_causes_are_unchanged()
    {
        Assert.True(ParkCause.TestSuspect.Retryable);
        Assert.True(ParkCause.CheckKeptFailing.Retryable);
        Assert.False(ParkCause.EnvironmentIssue.Retryable);
        Assert.False(ParkCause.UnknownFailure.Retryable);
    }
}
