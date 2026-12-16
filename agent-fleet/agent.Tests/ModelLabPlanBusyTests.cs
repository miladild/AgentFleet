namespace AgentFleet.Tests;

public sealed class ModelLabPlanBusyTests
{
    /// <summary>A clock the test moves by hand, so the age of a kept answer needs no sleep.</summary>
    private sealed class MovingClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_poll_within_one_second_reads_the_kept_answer_and_does_not_ask_the_plans()
    {
        int asks = 0;
        bool busy = false;
        var clock = new MovingClock();
        var planBusy = new ModelLabPlanBusy(() => { asks++; return busy; }, clock);
        Assert.False(planBusy.Cached());

        busy = true;
        clock.Now = clock.Now.AddMilliseconds(999);

        Assert.False(planBusy.Cached());
        Assert.Equal(1, asks);
    }

    [Fact]
    public void A_poll_one_second_after_the_last_answer_asks_the_plans_again()
    {
        int asks = 0;
        bool busy = false;
        var clock = new MovingClock();
        var planBusy = new ModelLabPlanBusy(() => { asks++; return busy; }, clock);
        Assert.False(planBusy.Cached());

        busy = true;
        clock.Now = clock.Now.AddSeconds(1);

        Assert.True(planBusy.Cached());
        Assert.Equal(2, asks);
    }

    [Fact]
    public void A_fresh_check_asks_even_while_the_kept_answer_is_young_and_then_replaces_it()
    {
        int asks = 0;
        bool busy = false;
        var clock = new MovingClock();
        var planBusy = new ModelLabPlanBusy(() => { asks++; return busy; }, clock);
        Assert.False(planBusy.Cached());

        busy = true;
        Assert.True(planBusy.Fresh());
        Assert.True(planBusy.Cached());

        Assert.Equal(2, asks);
    }

    [Fact]
    public void A_check_that_fails_is_not_kept_so_the_next_poll_asks_again()
    {
        int asks = 0;
        var clock = new MovingClock();
        var planBusy = new ModelLabPlanBusy(
            () =>
            {
                asks++;
                if (asks == 1) throw new InvalidOperationException("The plan store could not be read.");
                return true;
            },
            clock);

        Assert.Throws<InvalidOperationException>(() => planBusy.Cached());

        Assert.True(planBusy.Cached());
        Assert.Equal(2, asks);
    }

    [Fact]
    public void A_clock_that_moves_back_counts_as_no_kept_answer()
    {
        int asks = 0;
        var clock = new MovingClock();
        var planBusy = new ModelLabPlanBusy(() => { asks++; return false; }, clock);
        Assert.False(planBusy.Cached());

        clock.Now = clock.Now.AddMinutes(-5);

        Assert.False(planBusy.Cached());
        Assert.Equal(2, asks);
    }
}
