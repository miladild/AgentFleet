namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task A_worker_sync_that_fails_twice_uses_the_first_two_reconnect_pauses()
    {
        var delays = new List<TimeSpan>();
        var worker = new FakeWorkerWorkspaceSession("worker-a")
        {
            SyncFailure = new Renci.SshNet.Common.SshConnectionException("Connection lost."),
            SyncFailuresRemaining = 2
        };

        await SyncToHubRecordingPausesAsync(worker, delays);

        Assert.Equal(3, worker.SyncCalls);
        Assert.Equal(2, worker.ReconnectCalls);
        Assert.Equal([5d, 20d], delays.Select(delay => delay.TotalSeconds));
    }

    [Fact]
    public async Task A_worker_sync_connection_failure_reconnects_and_retries_in_the_plan()
    {
        var setup = NewWorkerSyncPlan();
        await RunThenDeleteProjectAsync(setup.Project, async () =>
        {
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                SyncFailure = new Renci.SshNet.Common.SshConnectionException("Connection lost."),
                SyncFailures = 1
            };

            await Runner(Agent(), Pass, workerWorkspaces: workspaces, fleetOptions: setup.Options, healthMonitor: setup.Health)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(1, Assert.Single(workspaces.Sessions).ReconnectCalls);
            Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
        });
    }

    [Fact]
    public async Task A_transport_failure_from_reconnect_uses_the_next_pause()
    {
        var delays = new List<TimeSpan>();
        var worker = new FakeWorkerWorkspaceSession("worker-a")
        {
            SyncFailure = new Renci.SshNet.Common.SshConnectionException("Connection lost."),
            SyncFailuresRemaining = 1,
            ReconnectFailure = new Renci.SshNet.Common.SshConnectionException("Reconnect failed."),
            ReconnectFailuresRemaining = 1
        };

        await SyncToHubRecordingPausesAsync(worker, delays);

        Assert.Equal(2, worker.SyncCalls);
        Assert.Equal(2, worker.ReconnectCalls);
        Assert.Equal([5d, 20d], delays.Select(delay => delay.TotalSeconds));
    }

    [Fact]
    public async Task A_worker_sync_connection_failure_that_repeats_parks_as_environment()
    {
        var setup = NewWorkerSyncPlan();
        await RunThenDeleteProjectAsync(setup.Project, async () =>
        {
            var delays = new List<TimeSpan>();
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                SyncFailure = new Renci.SshNet.Common.SshConnectionException("Connection lost."),
                SyncFailures = 8
            };

            await Runner(Agent(), Pass, delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; },
                    workerWorkspaces: workspaces, fleetOptions: setup.Options, healthMonitor: setup.Health)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Blocked, after.Status);
            Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
            FakeWorkerWorkspaceSession worker = Assert.Single(workspaces.Sessions);
            Assert.Equal(8, worker.SyncCalls);
            Assert.Equal(7, worker.ReconnectCalls);
            Assert.Equal([5d, 20d, 60d, 120d, 300d, 600d, 900d], delays.Select(delay => delay.TotalSeconds));
            Assert.Equal(2005d, delays.Sum(delay => delay.TotalSeconds));
            Assert.Equal(5, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.Waiting &&
                runEvent.Detail.StartsWith("Worker worker-a is unreachable", StringComparison.Ordinal)));
            Assert.Equal("environment", Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked).FailureSignature);
        });
    }

    [Fact]
    public async Task A_non_transport_worker_sync_failure_does_not_reconnect()
    {
        var setup = NewWorkerSyncPlan();
        await RunThenDeleteProjectAsync(setup.Project, async () =>
        {
            var delays = new List<TimeSpan>();
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                SyncFailure = new InvalidOperationException("Synthetic sync failure."),
                SyncFailures = 1
            };

            await Runner(Agent(), Pass, delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; },
                    workerWorkspaces: workspaces, fleetOptions: setup.Options, healthMonitor: setup.Health)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Blocked, after.Status);
            Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
            FakeWorkerWorkspaceSession worker = Assert.Single(workspaces.Sessions);
            Assert.Equal(1, worker.SyncCalls);
            Assert.Equal(0, worker.ReconnectCalls);
            Assert.DoesNotContain(delays, delay => delay != TimeSpan.Zero);
            Assert.Equal("environment", Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked).FailureSignature);
        });
    }
}
