
namespace AgentFleet.Tests;

public sealed partial class WeeklyFitProbeTests : IDisposable
{
    [Fact]
    public async Task A_machine_with_a_model_in_memory_is_skipped_and_tried_again_in_the_same_window()
    {
        Configure();
        UseNodes(HubNode, WorkerA);
        WindowClock clock = Clock(SundayAt(2, 30));
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, clock);
        _api.ExternallyLoaded = true;

        await weekly.TickAsync(CancellationToken.None);

        Assert.Empty(fit.List());
        Assert.DoesNotContain(_api.Requests, request => request.Path is "/api/chat" or "/api/generate");

        _api.ExternallyLoaded = false;
        FitProbeJobSnapshot started = await RunWeeklyAsync(weekly, fit);
        Assert.Equal("worker-a", started.Node);
    }

    [Fact]
    public async Task A_machine_that_does_not_answer_is_skipped_for_this_wake_up_and_the_others_are_still_measured()
    {
        Configure();
        UseNodes(HubNode, WorkerA, WorkerB);
        _api.Unresponsive.Add("192.0.2.10");
        FitProbeService fit = Fit();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fit.Finished += _ => finished.TrySetResult();

        await Weekly(fit, Clock(SundayAt(2, 30))).TickAsync(CancellationToken.None);

        Assert.Equal("worker-b", Assert.Single(fit.List()).Node);
        // The measurement runs on in the background after the tick, and it removes its marker file just before it raises
        // Finished. Waiting for that event keeps the folder cleanup in Dispose from racing with it.
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Only_one_measurement_runs_at_a_time()
    {
        Configure();
        UseNodes(HubNode, WorkerA, WorkerB);
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, Clock(SundayAt(2, 30)));
        _api.HoldChat = true;

        await weekly.TickAsync(CancellationToken.None);
        await _api.ChatStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await weekly.TickAsync(CancellationToken.None);

        FitProbeJobSnapshot running = Assert.Single(fit.List());
        Assert.Equal("worker-a", running.Node);
        Assert.True(fit.Cancel(running.Id));
        await WaitUntilAsync(() => fit.List().Single().State != "running", "The held measurement did not stop.");
    }

    [Fact]
    public async Task A_stopped_run_is_not_recorded_as_a_weekly_run_and_is_not_announced()
    {
        Configure();
        UseNodes(HubNode, WorkerA);
        var sender = new RecordingSender();
        FitProbeService fit = Fit();
        WeeklyFitProbeService weekly = Weekly(fit, Clock(SundayAt(2, 30)), sender);
        _api.HoldChat = true;
        await weekly.TickAsync(CancellationToken.None);
        await _api.ChatStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(fit.Cancel(fit.List().Single().Id));
        await WaitUntilAsync(() => fit.List().Single().State == "cancelled", "The stopped measurement did not stop.");

        Assert.Null(weekly.Status().LastRunUtc);
        Assert.Empty(sender.Notices);
    }
}
