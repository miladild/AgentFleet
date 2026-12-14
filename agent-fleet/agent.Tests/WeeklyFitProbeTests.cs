using System.Globalization;

namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests : IDisposable
{
    [Fact]
    public void The_test_calendar_has_the_days_the_tests_name()
    {
        Assert.Equal(DayOfWeek.Sunday, SundayAt(0).DayOfWeek);
        Assert.Equal(DayOfWeek.Saturday, SundayAt(0).AddDays(-1).DayOfWeek);
    }

    [Theory]
    [InlineData("2026-10-18T01:59", false)]
    [InlineData("2026-10-18T02:00", true)]
    [InlineData("2026-10-18T05:59", true)]
    [InlineData("2026-10-18T06:00", false)]
    [InlineData("2026-10-17T03:00", false)]
    [InlineData("2026-10-19T03:00", false)]
    public void The_window_opens_on_its_day_at_its_hour_and_closes_after_its_length(string local, bool open) =>
        Assert.Equal(open, WeeklyFitWindow.IsOpen(DateTime.Parse(local, CultureInfo.InvariantCulture), SundayMornings));

    [Theory]
    [InlineData("2026-10-18T21:59", false)]
    [InlineData("2026-10-18T22:00", true)]
    [InlineData("2026-10-18T23:30", true)]
    [InlineData("2026-10-19T00:30", true)]
    [InlineData("2026-10-19T01:59", true)]
    [InlineData("2026-10-19T02:00", false)]
    public void A_window_that_runs_past_midnight_stays_open_into_the_next_day(string local, bool open) =>
        Assert.Equal(open, WeeklyFitWindow.IsOpen(
            DateTime.Parse(local, CultureInfo.InvariantCulture), new FleetWeeklyProbeConfig(true, "sunday", 22, 4)));

    [Theory]
    [InlineData("2026-10-17T22:59", false)]
    [InlineData("2026-10-17T23:00", true)]
    [InlineData("2026-10-17T23:30", true)]
    [InlineData("2026-10-18T00:30", true)]
    [InlineData("2026-10-18T01:59", true)]
    [InlineData("2026-10-18T02:00", false)]
    public void A_saturday_window_runs_on_into_sunday(string local, bool open) =>
        Assert.Equal(open, WeeklyFitWindow.IsOpen(
            DateTime.Parse(local, CultureInfo.InvariantCulture), new FleetWeeklyProbeConfig(true, "saturday", 23, 3)));

    [Theory]
    [InlineData("2026-10-18T01:00", "2026-10-18T02:00")]
    [InlineData("2026-10-18T02:30", "2026-10-25T02:00")]
    [InlineData("2026-10-20T10:00", "2026-10-25T02:00")]
    public void The_next_opening_is_always_later_than_now(string now, string expected) =>
        Assert.Equal(
            DateTime.Parse(expected, CultureInfo.InvariantCulture),
            WeeklyFitWindow.NextOpening(DateTime.Parse(now, CultureInfo.InvariantCulture), SundayMornings));

    [Fact]
    public void On_the_night_the_clocks_go_back_the_window_is_shown_at_its_first_two_oclock()
    {
        // On 2026-10-25 the clocks go back at 03:00 summer time, so 02:00 happens twice. The window opens at the first one.
        TimeZoneInfo central = TimeZoneInfo.FindSystemTimeZoneById("Central European Standard Time");
        Configure();
        UseNodes(HubNode, WorkerA);

        WeeklyFitStatus status = Weekly(Fit(), Clock(new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.Zero), central)).Status();

        Assert.Equal(new DateTimeOffset(2026, 10, 25, 0, 0, 0, TimeSpan.Zero), status.NextWindowStartUtc);
    }

    [Fact]
    public async Task The_window_follows_the_machine_clock_not_utc()
    {
        // 00:30 UTC on a Sunday is 02:30 at UTC+2, inside the window. In UTC it is still before the window opens.
        TimeZoneInfo plusTwo = TimeZoneInfo.CreateCustomTimeZone("plus-two", TimeSpan.FromHours(2), "Plus two", "Plus two");
        Configure();
        UseNodes(HubNode, WorkerA);
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, Clock(SundayAt(0, 30), plusTwo));

        FitProbeJobSnapshot started = await RunWeeklyAsync(weekly, fit);

        Assert.Equal("worker-a", started.Node);
    }

    [Fact]
    public async Task Nothing_starts_once_the_window_has_closed()
    {
        Configure();
        UseNodes(HubNode, WorkerA);
        FitProbeService fit = Fit();

        await Weekly(fit, Clock(SundayAt(6, 0))).TickAsync(CancellationToken.None);

        Assert.Empty(fit.List());
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task Nothing_starts_once_the_window_has_closed_even_when_checking_an_earlier_machine_runs_past_its_end()
    {
        Configure();
        UseNodes(HubNode, WorkerA, WorkerB);
        WindowClock clock = Clock(SundayAt(5, 59).AddSeconds(50));
        _api.OnPs = () => clock.UtcNow = SundayAt(6, 0).AddSeconds(10);
        FitProbeService fit = Fit();

        await Weekly(fit, clock).TickAsync(CancellationToken.None);

        Assert.Empty(fit.List());
    }

    [Theory]
    [InlineData(PlanStatus.Running)]
    [InlineData(PlanStatus.Approved)]
    public async Task Nothing_is_measured_while_a_plan_is_running_or_approved_and_the_next_wake_up_after_it_measures(string status)
    {
        Configure();
        UseNodes(HubNode, WorkerA);
        WindowClock clock = Clock(SundayAt(2, 30));
        PlanRecord plan = _plans.Create(new PlanDraft("title", "goal", null, [], [], [], null, null,
            [new PlanStepInput("one", "detail", [], null, null)]));
        _plans.Update(plan.Id, current => current with { Status = status });
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock);

        await weekly.TickAsync(CancellationToken.None);
        Assert.Empty(fit.List());
        Assert.Empty(_api.Requests);

        _plans.Update(plan.Id, current => current with { Status = PlanStatus.Done });
        FitProbeJobSnapshot started = await RunWeeklyAsync(weekly, fit);
        Assert.Equal("worker-a", started.Node);
    }

    [Fact]
    public async Task Nothing_is_measured_while_a_model_lab_job_runs_and_the_next_wake_up_after_it_measures()
    {
        Configure();
        UseNodes(HubNode, WorkerA);
        var longJobs = new LabJobGate();
        LabJobLease comparison = longJobs.TryAcquire(ModelLabComparisonService.JobKind)!;
        FitProbeService fit = Fit(longJobs);
        WeeklyFitProbeService weekly = Weekly(fit, Clock(SundayAt(2, 30)));

        await weekly.TickAsync(CancellationToken.None);
        Assert.Empty(fit.List());
        Assert.Empty(_api.Requests);

        comparison.Dispose();
        FitProbeJobSnapshot started = await RunWeeklyAsync(weekly, fit);
        Assert.Equal("worker-a", started.Node);
    }
}
