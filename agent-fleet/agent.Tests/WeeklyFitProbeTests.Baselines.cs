
namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests : IDisposable
{
    [Fact]
    public async Task A_run_that_was_cut_short_is_not_the_baseline_for_the_next_comparison()
    {
        UseNodes(HubNode, WorkerA);
        WindowClock clock = RealWeekClock();
        var sender = new RecordingSender();
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock, sender);
        await RunWeeklyAsync(weekly, fit);

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.HoldChatFromContext = 24576;
        await weekly.TickAsync(CancellationToken.None);
        await _api.ChatStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        string stoppedId = fit.List().Single(job => job.State == "running").Id;
        Assert.True(fit.Cancel(stoppedId));
        await WaitUntilAsync(() => fit.List().Single(job => job.Id == stoppedId).State == "cancelled", "The stopped measurement did not stop.");
        _api.HoldChatFromContext = null;

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = context => (1.0, context == 32768 ? 50 : 100);
        FitProbeJobSnapshot complete = await RunWeeklyAsync(weekly, fit);

        Assert.Equal("complete", complete.State);
        WeeklyFitNotice notice = Assert.Single(sender.Notices);
        Assert.Contains("from 32768 to 24576", notice.Summary);
    }

    [Fact]
    public async Task A_measurement_that_stops_on_an_unexpected_error_is_recorded_as_failed_not_as_a_complete_run()
    {
        Configure();
        UseNodes(HubNode, WorkerA);
        _api.BreakTags = true;
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, Clock(SundayAt(2, 30)));

        await weekly.TickAsync(CancellationToken.None);
        await WaitUntilAsync(() => fit.List().Single().State != "running", "The measurement did not stop.");

        Assert.Equal("failed", fit.List().Single().State);
        Assert.Null(weekly.Status().LastRunUtc);
    }
}
