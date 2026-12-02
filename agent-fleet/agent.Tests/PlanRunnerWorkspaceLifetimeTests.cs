using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

// Every worker session a model attempt stages is disposed exactly once, and nothing uses it after that. These drive the
// serial path through the public run and count the disposals on each session.
public sealed class PlanRunnerWorkspaceLifetimeTests : PlanTestBase
{

    // Stages a counting session for each attempt; the first sync of each fails this many times to exercise the sync-failure path.
    private static StubWorkerManager CountingWorkspaces(int syncFailures = 0) =>
        StubWorkerManager.Stage(machine => new CountingWorkspaceSession(machine) { SyncFailuresRemaining = syncFailures });

    private PlanRunner Runner(IStepAgent agent, Func<string, string> verify, StubWorkerManager workspaces, TimeSpan? timeout = null,
        TimeSpan? stallLimit = null, TimeSpan? stallGrace = null) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(verify).WithAttemptTimeout(timeout).WithStallLimit(stallLimit)
            .WithStallGrace(stallGrace).WithWorkers(workspaces).WithoutDelays().Build();

    // A plan whose one step is pinned to a worker, so the runner stages a worker session for each attempt.
    private PlanRecord WorkerPlan()
    {
        PlanRecord plan = NewPlan(Step("worker step"));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        return Store.Approve(plan.Id, autoRetries: 0)!;
    }

    private static void AssertEverySessionDisposedOnceAndNeverUsedAfter(StubWorkerManager workspaces)
    {
        Assert.NotEmpty(workspaces.Sessions);
        for (int i = 0; i < workspaces.Sessions.Count; i++)
        {
            var session = (CountingWorkspaceSession)workspaces.Sessions[i];
            Assert.True(session.DisposeCalls == 1, $"session {i} was disposed {session.DisposeCalls} times");
            Assert.True(session.UseAfterDispose == 0, $"session {i} was used {session.UseAfterDispose} times after it was disposed");
        }
    }

    [Fact]
    public async Task A_successful_attempt_disposes_its_session_once_after_the_check()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = CountingWorkspaces();

        await Runner(FakeStepAgent.Replying(), Pass, workspaces).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        AssertEverySessionDisposedOnceAndNeverUsedAfter(workspaces);
    }

    [Fact]
    public async Task A_model_call_that_fails_after_staging_disposes_its_session_once_and_the_retry_finishes()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = CountingWorkspaces();
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) => ++calls == 1
            ? throw new InvalidOperationException("unexpected model failure")
            : Task.FromResult("Done."));

        await Runner(agent, Pass, workspaces).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.True(workspaces.Sessions.Count >= 2);
        AssertEverySessionDisposedOnceAndNeverUsedAfter(workspaces);
    }

    [Fact]
    public async Task A_model_call_that_runs_out_of_time_after_staging_disposes_its_session_once()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = CountingWorkspaces();
        int calls = 0;
        var agent = new FakeStepAgent(async (_, _, ct) =>
        {
            if (++calls == 1)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return "Done.";
        });

        await Runner(agent, Pass, workspaces, timeout: TimeSpan.FromMilliseconds(150)).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        AssertEverySessionDisposedOnceAndNeverUsedAfter(workspaces);
    }

    [Fact]
    public async Task A_model_that_stops_answering_after_staging_disposes_its_session_once()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = CountingWorkspaces();
        int calls = 0;
        var agent = new FakeStepAgent(async (_, _, ct) =>
        {
            if (++calls == 1)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return "Done.";
        });
        PlanRunner runner = Runner(agent, Pass, workspaces, stallLimit: TimeSpan.FromMilliseconds(100), stallGrace: TimeSpan.FromMilliseconds(50));

        await runner.RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        AssertEverySessionDisposedOnceAndNeverUsedAfter(workspaces);
    }

    [Fact]
    public async Task A_worker_that_cannot_sync_after_the_model_answers_has_its_session_disposed_once()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = CountingWorkspaces(syncFailures: 1);

        await Runner(FakeStepAgent.Replying(), Pass, workspaces).RunPlanAsync(plan.Id, default);

        AssertEverySessionDisposedOnceAndNeverUsedAfter(workspaces);
    }

    [Fact]
    public async Task A_run_stopped_while_the_model_is_working_still_disposes_the_session_it_staged()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = CountingWorkspaces();
        var started = new TaskCompletionSource();
        var agent = new FakeStepAgent(async (_, _, ct) => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return string.Empty; });
        PlanRunner runner = Runner(agent, Pass, workspaces);

        Task run = runner.RunPlanAsync(plan.Id, default);
        await started.Task;
        Assert.True(runner.Stop(plan.Id));
        await run;

        Assert.Equal(PlanStatus.Blocked, Store.Get(plan.Id)!.Status);
        AssertEverySessionDisposedOnceAndNeverUsedAfter(workspaces);
    }


    // Counts the disposals of one staged session and any call that arrives after the first disposal. A sync can fail
    // this many times before it succeeds.
    private sealed class CountingWorkspaceSession(string machine) : StubWorkerSession(machine)
    {
        public int DisposeCalls { get; private set; }

        /// <summary>How many calls arrived after the session was disposed.</summary>
        public int UseAfterDispose { get; private set; }

        public int SyncFailuresRemaining { get; set; }

        private void Use()
        {
            if (DisposeCalls > 0) UseAfterDispose++;
        }

        public override Task<bool> AnswersAsync(CancellationToken cancellationToken)
        {
            Use();
            return Task.FromResult(true);
        }

        public override string SnapshotId()
        {
            Use();
            return "synthetic-snapshot";
        }

        public override Dictionary<string, string> BaselineHashes()
        {
            Use();
            return new(StringComparer.OrdinalIgnoreCase) { ["a.cs"] = "baseline" };
        }

        public override IDisposable Enter()
        {
            Use();
            return NoopDisposable.Instance;
        }

        public override Task SyncToHubAsync(CancellationToken cancellationToken)
        {
            Use();
            if (SyncFailuresRemaining > 0)
            {
                SyncFailuresRemaining--;
                throw new InvalidOperationException("Synthetic sync failure.");
            }

            return Task.CompletedTask;
        }

        public override Task RefreshFromHubAsync(CancellationToken cancellationToken)
        {
            Use();
            return Task.CompletedTask;
        }

        public override Task ReconnectAsync(CancellationToken cancellationToken)
        {
            Use();
            return Task.CompletedTask;
        }

        public override Task<IReadOnlyList<string>> RestoreFrozenTestsAsync(CancellationToken cancellationToken)
        {
            Use();
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public override void Dispose() => DisposeCalls++;
    }
}
