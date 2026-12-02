namespace AgentFleet.Tests;

public sealed partial class StepBaselineStoreTests
{
    // A stop mark is returned once, then it is gone.
    [Fact]
    public void A_stop_mark_is_returned_once_then_gone()
    {
        Assert.True(_store.SaveStopMark(PlanId, 1, "ABCDEF"));

        Assert.Equal("ABCDEF", _store.TakeStopMark(PlanId, 1));
        Assert.Null(_store.TakeStopMark(PlanId, 1));
    }

    [Fact]
    public void A_stop_mark_without_a_fingerprint_reads_as_empty_so_the_caller_retakes()
    {
        Assert.True(_store.SaveStopMark(PlanId, 1, null));

        Assert.Equal(string.Empty, _store.TakeStopMark(PlanId, 1));
    }

    [Fact]
    public void A_damaged_stop_mark_reads_as_empty_so_the_caller_retakes()
    {
        Assert.True(_store.SaveStopMark(PlanId, 1, "ABCDEF"));
        File.WriteAllText(Path.Combine(StepFolder(1), "stopped.json"), "{ broken");

        Assert.Equal(string.Empty, _store.TakeStopMark(PlanId, 1));
        Assert.Null(_store.TakeStopMark(PlanId, 1));
    }
}
