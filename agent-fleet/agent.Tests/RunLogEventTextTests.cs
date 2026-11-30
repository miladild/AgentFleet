namespace AgentFleet.Tests;

/// <summary>
/// Checks how the run-log text helper compares a complete event list: a measured duration in a model-finished detail
/// must not matter, while any other number in a detail must still be compared.
/// </summary>
public sealed class RunLogEventTextTests
{
    [Fact]
    public void Model_finished_seconds_are_not_compared()
    {
        string expected = RunLogEventText.Describe([EndedAttempt("Model finished after 0 s: x")], null);

        RunLogEventText.AssertEventList(expected, [EndedAttempt("Model finished after 17 s: x")], null);
    }

    [Fact]
    public void Other_numbers_in_a_detail_are_still_compared()
    {
        string expected = RunLogEventText.Describe([EndedAttempt("Put back 2 files")], null);

        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() =>
            RunLogEventText.AssertEventList(expected, [EndedAttempt("Put back 3 files")], null));
    }

    private static PlanRunEvent EndedAttempt(string detail) =>
        new(DateTimeOffset.UnixEpoch, 1, 1, "attempt-ended", "standard", null, detail);
}
