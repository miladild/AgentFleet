
namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests : IDisposable
{
    [Fact]
    public async Task The_first_measurement_of_a_machine_is_never_a_regression()
    {
        UseNodes(HubNode, WorkerA);
        var sender = new RecordingSender();
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, RealWeekClock(), sender);
        _api.Behaviour = _ => (1.0, 50);

        FitProbeJobSnapshot first = await RunWeeklyAsync(weekly, fit);

        Assert.Equal("complete", first.State);
        Assert.Empty(sender.Notices);
        Assert.Null(weekly.Status().Nodes.Single().Regression);
        Assert.Equal(FleetSetupService.Ok, weekly.Check()!.Status);
    }

    [Fact]
    public async Task A_smaller_recommended_context_is_a_regression_with_the_old_and_new_sizes()
    {
        UseNodes(HubNode, WorkerA);
        WindowClock clock = RealWeekClock();
        var sender = new RecordingSender();
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock, sender);
        await RunWeeklyAsync(weekly, fit);

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = context => (1.0, context == 32768 ? 50 : 100);
        FitProbeJobSnapshot second = await RunWeeklyAsync(weekly, fit);

        Assert.Equal("complete", second.State);
        WeeklyFitNotice notice = Assert.Single(sender.Notices);
        Assert.Equal("worker-a", notice.Node);
        Assert.Equal("model-x", notice.Model);
        Assert.Contains("from 32768 to 24576", notice.Summary);
        WeeklyFitNodeStatus node = weekly.Status().Nodes.Single();
        Assert.Equal(second.FinishedAtUtc, weekly.Status().LastRunUtc);
        Assert.NotNull(node.LastMeasuredUtc);
        Assert.Contains("from 32768 to 24576", node.Regression!.Summary);
        SetupCheck check = weekly.Check()!;
        Assert.Equal(FleetSetupService.Warn, check.Status);
        Assert.Contains("worker-a (model-x)", check.Detail);
        Assert.Contains("Speed only, not coding skill.", check.Detail);
    }

    [Fact]
    public async Task A_model_that_no_longer_fully_fits_is_a_regression()
    {
        UseNodes(HubNode, WorkerA);
        WindowClock clock = RealWeekClock();
        var sender = new RecordingSender();
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock, sender);
        await RunWeeklyAsync(weekly, fit);

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = _ => (1.0, 50);
        await RunWeeklyAsync(weekly, fit);

        WeeklyFitNotice notice = Assert.Single(sender.Notices);
        Assert.Equal("the model no longer fully fits on the graphics card", notice.Summary);
    }

    [Theory]
    [InlineData(0.20, false)]
    [InlineData(0.25, false)]
    [InlineData(0.26, true)]
    public async Task A_speed_loss_at_one_size_is_a_regression_only_when_it_is_more_than_a_quarter(double loss, bool regressed)
    {
        UseNodes(HubNode, WorkerA);
        WindowClock clock = RealWeekClock();
        var sender = new RecordingSender();
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock, sender);
        await RunWeeklyAsync(weekly, fit);

        clock.UtcNow = clock.UtcNow.AddDays(7);
        _api.Behaviour = context => (context == 16384 ? 1.0 / (1 - loss) : 1.0, 100);
        await RunWeeklyAsync(weekly, fit);

        if (regressed)
        {
            WeeklyFitNotice notice = Assert.Single(sender.Notices);
            Assert.Contains("speed at 16384 went from 64.0 to 47.4 tokens per second (down 26 percent)", notice.Summary);
        }
        else
        {
            Assert.Empty(sender.Notices);
            Assert.Null(weekly.Status().Nodes.Single().Regression);
        }
    }

    [Fact]
    public async Task A_different_model_on_the_same_machine_is_not_compared()
    {
        UseNodes(HubNode, WorkerA);
        WindowClock clock = RealWeekClock();
        SeedHistory("worker-a", "model-y", clock.UtcNow.AddDays(-1), tokensPerSecond: 200, context: 32768);
        var sender = new RecordingSender();
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock, sender);

        FitProbeJobSnapshot started = await RunWeeklyAsync(weekly, fit);

        Assert.Equal("complete", started.State);
        Assert.Empty(sender.Notices);
        Assert.Null(weekly.Status().Nodes.Single().Regression);
    }
}
