
namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests : IDisposable
{
    [Fact]
    public async Task Only_workers_not_measured_in_the_last_six_days_are_measured()
    {
        Configure();
        UseNodes(HubNode, WorkerA, WorkerB, VisionNode, OpenAiNode);
        WindowClock clock = Clock(SundayAt(2, 30));
        SeedHistory("worker-a", "model-x", clock.UtcNow.AddDays(-2));
        FitProbeService fit = Fit();

        FitProbeJobSnapshot started = await RunWeeklyAsync(Weekly(fit, clock), fit);

        Assert.Equal("worker-b", started.Node);
        Assert.All(_api.Requests, request => Assert.Equal("192.0.2.11", request.Host));
    }

    [Fact]
    public async Task The_hub_and_the_other_non_workers_are_never_contacted()
    {
        Configure();
        UseNodes(HubNode, VisionNode, OpenAiNode, WorkerA);
        WindowClock clock = Clock(SundayAt(2, 30));
        SeedHistory("worker-a", "model-x", clock.UtcNow.AddDays(-1));
        FitProbeService fit = Fit();

        await Weekly(fit, clock).TickAsync(CancellationToken.None);

        Assert.Empty(fit.List());
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task The_plan_fallback_node_is_the_hub_even_under_another_name()
    {
        Configure();
        FleetNodeConfig fallbackBox = new("heavy-box", "http://192.0.2.20:11434/v1", "model-x", "heavy", "heavy", Fallback: true);
        UseNodes(fallbackBox, WorkerA);
        WindowClock clock = Clock(SundayAt(2, 30));
        SeedHistory("worker-a", "model-x", clock.UtcNow.AddDays(-1));
        FitProbeService fit = Fit();

        await Weekly(fit, clock).TickAsync(CancellationToken.None);

        Assert.Empty(fit.List());
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task This_computer_is_never_measured_even_when_it_is_not_the_hub()
    {
        Configure();
        FleetNodeConfig thisComputer = new("workstation", "http://127.0.0.1:11434/v1", "model-x", "worker", "standard");
        UseNodes(HubNode, thisComputer, WorkerA);
        WindowClock clock = Clock(SundayAt(2, 30));
        SeedHistory("worker-a", "model-x", clock.UtcNow.AddDays(-1));
        FitProbeService fit = Fit();

        await Weekly(fit, clock).TickAsync(CancellationToken.None);

        Assert.Empty(fit.List());
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task Machines_never_measured_come_first_and_then_the_one_measured_longest_ago()
    {
        Configure();
        UseNodes(HubNode, WorkerA, WorkerB);
        WindowClock clock = Clock(SundayAt(2, 30));
        SeedHistory("worker-a", "model-x", clock.UtcNow.AddDays(-8));
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock);

        Assert.Equal("worker-b", (await RunWeeklyAsync(weekly, fit)).Node);
        Assert.Equal("worker-a", (await RunWeeklyAsync(weekly, fit)).Node);
    }

    [Fact]
    public async Task A_measurement_dated_in_the_future_does_not_keep_its_machine_out_of_the_weekly_run()
    {
        Configure();
        UseNodes(HubNode, WorkerA);
        WindowClock clock = Clock(SundayAt(2, 30));
        SeedHistory("worker-a", "model-x", clock.UtcNow.AddDays(10));
        FitProbeService fit = Fit();

        await Weekly(fit, clock).TickAsync(CancellationToken.None);

        Assert.Equal("worker-a", Assert.Single(fit.List()).Node);
    }
}
