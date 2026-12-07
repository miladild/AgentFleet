namespace AgentFleet.Tests;

// Runner-level tests of a stop that arrives while an attempt's work is being brought to the hub. The worker session the attempt
// staged must be given up exactly once, and nothing may use it afterwards, whichever part of the publish the stop interrupts.
public sealed partial class PlanRunnerTestsAttemptPublish : PlanRunnerTestBase
{
    // Counts Dispose calls and any use after the first Dispose. The first sync loses its connection, so the publish waits to reconnect.
    private sealed class CountingWorkerSession(string machine) : StubWorkerSession(machine)
    {
        public int Disposes { get; private set; }
        public int UseAfterDispose { get; private set; }
        public int SyncCalls { get; private set; }

        private void Use()
        {
            if (Disposes > 0) UseAfterDispose++;
        }

        public override Task<bool> AnswersAsync(CancellationToken cancellationToken) { Use(); return Task.FromResult(true); }
        public override string SnapshotId() { Use(); return "synthetic-snapshot"; }
        public override Dictionary<string, string> BaselineHashes() { Use(); return new(StringComparer.OrdinalIgnoreCase); }
        public override IDisposable Enter() { Use(); return NoopDisposable.Instance; }

        public override Task SyncToHubAsync(CancellationToken cancellationToken)
        {
            Use();
            SyncCalls++;
            if (SyncCalls == 1) throw new Renci.SshNet.Common.SshConnectionException("Client not connected.");
            return Task.CompletedTask;
        }

        public override Task RefreshFromHubAsync(CancellationToken cancellationToken) { Use(); return Task.CompletedTask; }
        public override Task ReconnectAsync(CancellationToken cancellationToken) { Use(); return Task.CompletedTask; }

        public override void Dispose() => Disposes++;
    }

    [Fact]
    public async Task A_stop_while_an_attempt_waits_to_reconnect_for_its_publish_gives_up_the_worker_session_once()
    {
        var setup = NewWorkerSyncPlan();
        try
        {
            var reachedReconnectWait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var workspaces = new StubWorkerManager(machine => new CountingWorkerSession(machine), _ => new WorkerWorkspaceResume(null, NothingToRecover));
            Task Delay(TimeSpan delay, CancellationToken cancellationToken)
            {
                reachedReconnectWait.TrySetResult(true);
                return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            PlanRunner runner = Runner(FakeStepAgent.Replying(), Pass, delayAsync: Delay, workerWorkspaces: workspaces,
                fleetOptions: setup.Options, healthMonitor: setup.Health);
            Task running = runner.RunPlanAsync(setup.Plan.Id, default);
            await reachedReconnectWait.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.True(runner.Stop(setup.Plan.Id));
            await running.WaitAsync(TimeSpan.FromSeconds(30));

            var session = (CountingWorkerSession)Assert.Single(workspaces.Sessions);
            Assert.Equal(1, session.Disposes);
            Assert.Equal(0, session.UseAfterDispose);
            Assert.Equal(PlanStatus.Blocked, Store.Get(setup.Plan.Id)!.Status);
        }
        finally
        {
            ScratchPaths.DeleteTree(setup.Project);
        }
    }
}
