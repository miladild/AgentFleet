namespace AgentFleet.Tests;

// Runner-level tests of a stop that arrives while an attempt's work is being brought to the hub. The worker session the attempt
// staged must be given up exactly once, and nothing may use it afterwards, whichever part of the publish the stop interrupts.
public sealed partial class PlanRunnerTests
{
    private sealed class CountingWorkerWorkspaceManager(WorkerWorkspaceRecoveryAnalysis recovery) : IWorkerWorkspaceManager
    {
        public List<CountingWorkerSession> Sessions { get; } = [];

        public Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken)
        {
            var session = new CountingWorkerSession(machine);
            Sessions.Add(session);
            return Task.FromResult<IWorkerWorkspaceSession>(session);
        }

        public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(PlanRecord plan, PlanStep step, WorkerWorkspaceBaseline baseline,
            CancellationToken cancellationToken) => Task.FromResult(new WorkerWorkspaceResume(null, recovery));
    }

    // Counts Dispose calls and any use after the first Dispose. The first sync loses its connection, so the publish waits to reconnect.
    private sealed class CountingWorkerSession(string machine) : IWorkerWorkspaceSession
    {
        public int Disposes { get; private set; }
        public int UseAfterDispose { get; private set; }
        public int SyncCalls { get; private set; }

        private void Use()
        {
            if (Disposes > 0) UseAfterDispose++;
        }

        public string Machine => machine;
        public string Platform => "linux";
        public TimeSpan CommandTimeout => TimeSpan.FromMinutes(2);
        public Task<bool> AnswersAsync(CancellationToken cancellationToken) { Use(); return Task.FromResult(true); }
        public string SnapshotId() { Use(); return "synthetic-snapshot"; }
        public Dictionary<string, string> BaselineHashes() { Use(); return new(StringComparer.OrdinalIgnoreCase); }
        public IDisposable Enter() { Use(); return new NoopScope(); }

        public Task SyncToHubAsync(CancellationToken cancellationToken)
        {
            Use();
            SyncCalls++;
            if (SyncCalls == 1) throw new Renci.SshNet.Common.SshConnectionException("Client not connected.");
            return Task.CompletedTask;
        }

        public Task RefreshFromHubAsync(CancellationToken cancellationToken) { Use(); return Task.CompletedTask; }
        public Task ReconnectAsync(CancellationToken cancellationToken) { Use(); return Task.CompletedTask; }

        public void Dispose() => Disposes++;

        private sealed class NoopScope : IDisposable
        {
            public void Dispose() { }
        }
    }

    [Fact]
    public async Task A_stop_while_an_attempt_waits_to_reconnect_for_its_publish_gives_up_the_worker_session_once()
    {
        var setup = NewWorkerSyncPlan();
        try
        {
            var reachedReconnectWait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var workspaces = new CountingWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []));
            Task Delay(TimeSpan delay, CancellationToken cancellationToken)
            {
                reachedReconnectWait.TrySetResult(true);
                return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            PlanRunner runner = Runner(Agent(), Pass, delayAsync: Delay, workerWorkspaces: workspaces,
                fleetOptions: setup.Options, healthMonitor: setup.Health);
            Task running = runner.RunPlanAsync(setup.Plan.Id, default);
            await reachedReconnectWait.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(runner.Stop(setup.Plan.Id));
            await running.WaitAsync(TimeSpan.FromSeconds(30));

            CountingWorkerSession session = Assert.Single(workspaces.Sessions);
            Assert.Equal(1, session.Disposes);
            Assert.Equal(0, session.UseAfterDispose);
            Assert.Equal(PlanStatus.Blocked, Store.Get(setup.Plan.Id)!.Status);
        }
        finally
        {
            Directory.Delete(setup.Project, recursive: true);
        }
    }
}
