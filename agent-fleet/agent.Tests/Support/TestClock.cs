namespace AgentFleet.Tests;

/// <summary>Fixed points in time shared by tests that compare or print the same moment.</summary>
internal static class TestClock
{
    /// <summary>Noon UTC on 14 October 2026: the "now" that the bench and model result tests use.</summary>
    public static readonly DateTimeOffset Noon = new(2026, 10, 14, 12, 0, 0, TimeSpan.Zero);
}
