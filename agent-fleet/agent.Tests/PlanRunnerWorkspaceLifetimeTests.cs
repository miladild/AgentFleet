using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// Every worker session a model attempt stages is disposed exactly once, and nothing uses it after that. These drive the
// serial path through the public run and count the disposals on each session.
public sealed class PlanRunnerWorkspaceLifetimeTests : PlanTestBase
{
    private static readonly FakeValidator Valid = new(code => new DiagramCheck(true, true, code, null));

    private static string Pass(string _) => "Exit code: 0\n--- stdout ---\nok";

    private PlanRunner Runner(IStepAgent agent, Func<string, string> verify, CountingWorkspaceManager workspaces, TimeSpan? timeout = null) =>
        new(Store, new PlanTools(Store, Valid, (command, _, _) => Task.FromResult(verify(command))), agent, NullLogger.Instance, timeout,
            transientDelay: _ => TimeSpan.Zero, delayAsync: (_, _) => Task.CompletedTask, workerWorkspaces: workspaces);

    // A plan whose one step is pinned to a worker, so the runner stages a worker session for each attempt.
    private PlanRecord WorkerPlan()
    {
        PlanRecord plan = NewPlan(Step("worker step"));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        return Store.Approve(plan.Id, autoRetries: 0)!;
    }

    private static void AssertEverySessionDisposedOnceAndNeverUsedAfter(CountingWorkspaceManager workspaces)
    {
        Assert.NotEmpty(workspaces.Sessions);
        for (int i = 0; i < workspaces.Sessions.Count; i++)
        {
            CountingWorkspaceSession session = workspaces.Sessions[i];
            Assert.True(session.DisposeCalls == 1, $"session {i} was disposed {session.DisposeCalls} times");
            Assert.True(session.UseAfterDispose == 0, $"session {i} was used {session.UseAfterDispose} times after it was disposed");
        }
    }

    [Fact]
    public async Task A_successful_attempt_disposes_its_session_once_after_the_check()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = new CountingWorkspaceManager();

        await Runner(new FakeStepAgent((_, _, _) => Task.FromResult("Done.")), Pass, workspaces).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        AssertEverySessionDisposedOnceAndNeverUsedAfter(workspaces);
    }

    [Fact]
    public async Task A_model_call_that_fails_after_staging_disposes_its_session_once_and_the_retry_finishes()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = new CountingWorkspaceManager();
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
        var workspaces = new CountingWorkspaceManager();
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
        var workspaces = new CountingWorkspaceManager();
        int calls = 0;
        var agent = new FakeStepAgent(async (_, _, ct) =>
        {
            if (++calls == 1)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return "Done.";
        });
        PlanRunner runner = Runner(agent, Pass, workspaces);
        runner.StallLimit = TimeSpan.FromMilliseconds(100);
        runner.StallGrace = TimeSpan.FromMilliseconds(50);

        await runner.RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        AssertEverySessionDisposedOnceAndNeverUsedAfter(workspaces);
    }

    [Fact]
    public async Task A_worker_that_cannot_sync_after_the_model_answers_has_its_session_disposed_once()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = new CountingWorkspaceManager { SyncFailuresRemaining = 1 };

        await Runner(Agent(), Pass, workspaces).RunPlanAsync(plan.Id, default);

        AssertEverySessionDisposedOnceAndNeverUsedAfter(workspaces);
    }

    [Fact]
    public async Task A_run_stopped_while_the_model_is_working_still_disposes_the_session_it_staged()
    {
        PlanRecord plan = WorkerPlan();
        var workspaces = new CountingWorkspaceManager();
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

    private static FakeStepAgent Agent() => new((_, _, _) => Task.FromResult("Done."));

    // Hands out a counting session for each staging. Its fake sync can fail once to exercise the sync-failure path.
    private sealed class CountingWorkspaceManager : IWorkerWorkspaceManager
    {
        public List<CountingWorkspaceSession> Sessions { get; } = [];
        public int SyncFailuresRemaining { get; init; }

        public Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken)
        {
            var session = new CountingWorkspaceSession(machine) { SyncFailuresRemaining = SyncFailuresRemaining };
            Sessions.Add(session);
            return Task.FromResult<IWorkerWorkspaceSession>(session);
        }

        public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(PlanRecord plan, PlanStep step, WorkerWorkspaceBaseline baseline,
            CancellationToken cancellationToken) =>
            throw new InvalidOperationException("No interrupted worker is part of these tests.");
    }

    private sealed class CountingWorkspaceSession(string machine) : IWorkerWorkspaceSession
    {
        public int DisposeCalls { get; private set; }

        /// <summary>How many calls arrived after the session was disposed.</summary>
        public int UseAfterDispose { get; private set; }

        public int SyncFailuresRemaining { get; set; }

        public string Machine => machine;
        public string Platform => "linux";
        public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromMinutes(2);

        private void Use()
        {
            if (DisposeCalls > 0) UseAfterDispose++;
        }

        public Task<bool> AnswersAsync(CancellationToken cancellationToken)
        {
            Use();
            return Task.FromResult(true);
        }

        public string SnapshotId()
        {
            Use();
            return "synthetic-snapshot";
        }

        public Dictionary<string, string> BaselineHashes()
        {
            Use();
            return new(StringComparer.OrdinalIgnoreCase) { ["a.cs"] = "baseline" };
        }

        public IDisposable Enter()
        {
            Use();
            return new NoopScope();
        }

        public Task SyncToHubAsync(CancellationToken cancellationToken)
        {
            Use();
            if (SyncFailuresRemaining > 0)
            {
                SyncFailuresRemaining--;
                throw new InvalidOperationException("Synthetic sync failure.");
            }

            return Task.CompletedTask;
        }

        public Task RefreshFromHubAsync(CancellationToken cancellationToken)
        {
            Use();
            return Task.CompletedTask;
        }

        public Task ReconnectAsync(CancellationToken cancellationToken)
        {
            Use();
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<string>> RestoreFrozenTestsAsync(CancellationToken cancellationToken)
        {
            Use();
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        public void Dispose() => DisposeCalls++;

        private sealed class NoopScope : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
