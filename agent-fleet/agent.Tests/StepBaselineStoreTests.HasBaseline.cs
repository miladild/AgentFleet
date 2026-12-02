namespace AgentFleet.Tests;

public sealed partial class StepBaselineStoreTests
{
    [Fact]
    public void A_step_has_no_baseline_before_a_save()
    {
        Assert.False(_store.HasBaseline(PlanId, 1));
    }

    [Fact]
    public void A_saved_step_has_a_baseline()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        Assert.True(_store.HasBaseline(PlanId, 1));
        Assert.False(_store.HasBaseline(PlanId, 2));
    }

    [Fact]
    public void A_damaged_baseline_file_still_counts_as_a_baseline()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));
        File.WriteAllText(BaselinePath(1), "{ this is not json");

        Assert.True(_store.HasBaseline(PlanId, 1));
    }

    [Fact]
    public void A_deleted_step_has_no_baseline()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        _store.Delete(PlanId, 1);

        Assert.False(_store.HasBaseline(PlanId, 1));
    }

    [Theory]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef0123456789abcde")]
    [InlineData("0123456789abcdef0123456789abcdef/..")]
    public void An_invalid_plan_id_has_no_baseline(string planId)
    {
        Assert.False(_store.HasBaseline(planId, 1));
    }

    [Fact]
    public void A_step_id_below_one_has_no_baseline()
    {
        Assert.True(_store.Save(PlanId, 1, _project, Baseline()));

        Assert.False(_store.HasBaseline(PlanId, 0));
    }

    [Fact]
    public void A_stop_mark_alone_is_not_a_baseline()
    {
        Assert.True(_store.SaveStopMark(PlanId, 1, "ABCDEF"));

        Assert.False(_store.HasBaseline(PlanId, 1));
    }
}
