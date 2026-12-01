
namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests : IDisposable
{
    [Fact]
    public async Task A_regression_that_stays_open_is_announced_once_and_one_that_clears_is_announced_again_later()
    {
        UseNodes(HubNode, WorkerA);
        WindowClock clock = RealWeekClock();
        var sender = new RecordingSender();
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock, sender);

        await RunWeeklyAsync(weekly, fit);

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = context => (1.0, context == 32768 ? 50 : 100);
        await RunWeeklyAsync(weekly, fit);
        Assert.Single(sender.Notices);
        DateTimeOffset firstSince = weekly.Status().Nodes.Single().Regression!.Since;

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = context => (1.0, context >= 24576 ? 50 : 100);
        await RunWeeklyAsync(weekly, fit);
        Assert.Single(sender.Notices);
        WeeklyFitRegressionView stillOpen = weekly.Status().Nodes.Single().Regression!;
        Assert.Equal(firstSince, stillOpen.Since);
        Assert.Contains("from 24576 to 16384", stillOpen.Summary);
        Assert.Equal(FleetSetupService.Warn, weekly.Check()!.Status);

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = _ => (1.0, 100);
        await RunWeeklyAsync(weekly, fit);
        Assert.Single(sender.Notices);
        Assert.Null(weekly.Status().Nodes.Single().Regression);
        Assert.Equal(FleetSetupService.Ok, weekly.Check()!.Status);

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = context => (1.0, context == 32768 ? 50 : 100);
        await RunWeeklyAsync(weekly, fit);
        Assert.Equal(2, sender.Notices.Count);
        Assert.NotEqual(firstSince, weekly.Status().Nodes.Single().Regression!.Since);
    }

    [Fact]
    public async Task An_open_regression_survives_a_restart_so_it_is_not_announced_again()
    {
        UseNodes(HubNode, WorkerA);
        WindowClock clock = RealWeekClock();
        var sender = new RecordingSender();
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock, sender);
        await RunWeeklyAsync(weekly, fit);
        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = context => (1.0, context == 32768 ? 50 : 100);
        await RunWeeklyAsync(weekly, fit);
        DateTimeOffset since = weekly.Status().Nodes.Single().Regression!.Since;

        FitProbeService restartedFit = Fit();
        WeeklyFitProbeService restarted = Weekly(restartedFit, clock, sender);
        Assert.Equal(since, restarted.Status().Nodes.Single().Regression!.Since);
        Assert.NotNull(restarted.Status().LastRunUtc);

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = context => (1.0, context >= 24576 ? 50 : 100);
        await RunWeeklyAsync(restarted, restartedFit);

        Assert.Single(sender.Notices);
        Assert.Equal(since, restarted.Status().Nodes.Single().Regression!.Since);
    }
}
