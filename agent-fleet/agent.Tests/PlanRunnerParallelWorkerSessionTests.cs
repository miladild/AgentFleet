namespace AgentFleet.Tests;

/// <summary>
/// The worker session of each parallel first attempt: every session is disposed exactly once, and none is used after it is
/// disposed. A retry stages its own session, so it never receives a disposed one.
/// </summary>
public sealed partial class PlanRunnerTests
{
    // Counts disposals and any use after the first disposal. The sync reports the step it came from, so the manager can
    // signal when step 1 has synced its files.
    private sealed class CountedWorkerSession(string machine, int stepId, Action<int> onSync) : StubWorkerSession(machine)
    {
        public int StepId => stepId;

        public int DisposeCalls { get; private set; }

        public int UsesAfterDispose { get; private set; }

        private void Use()
        {
            if (DisposeCalls > 0)
            {
                UsesAfterDispose++;
            }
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
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["a.cs"] = "baseline" };
        }

        public override IDisposable Enter()
        {
            Use();
            return NoopDisposable.Instance;
        }

        public override Task SyncToHubAsync(CancellationToken cancellationToken)
        {
            Use();
            onSync(stepId);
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

    private sealed class CountedWorkerManager : IWorkerWorkspaceManager
    {
        private readonly object _gate = new();

        /// <summary>Completes when the session of step 1 has synced its files to the hub.</summary>
        public TaskCompletionSource StepOneSynced { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<CountedWorkerSession> Sessions { get; } = [];

        public Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken)
        {
            var session = new CountedWorkerSession(machine, step.Id, stepId =>
            {
                if (stepId == 1)
                {
                    StepOneSynced.TrySetResult();
                }
            });
            lock (_gate)
            {
                Sessions.Add(session);
            }

            return Task.FromResult<IWorkerWorkspaceSession>(session);
        }

        public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(PlanRecord plan, PlanStep step, WorkerWorkspaceBaseline baseline,
            CancellationToken cancellationToken) =>
            Task.FromResult(new WorkerWorkspaceResume(null, NothingToRecover));

        public Task<FailFirstCheckResult> RunScratchCheckAsync(ScratchCheckTarget target, IWorkerWorkspaceSession workspace,
            IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken) =>
            Task.FromException<FailFirstCheckResult>(new NotSupportedException("Scratch checks are not supported by this workspace manager."));
    }

    // Two steps of one parallel group on two workers (one tier each), run through the group runner directly. The public run
    // falls back to running in order whenever worker workspaces are used, so the group is entered directly here.
    private (PlanRunner Runner, PlanRecord Plan) ParallelWorkerGroup(Func<string, string> verify, IStepAgent agent, CountedWorkerManager workers)
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetOptions options = OptionsWithNodes(hub,
            WorkerNode("worker-a", "standard"),
            WorkerNode("worker-b", "light"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("Group", "Two workers at once", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
        [
            new PlanStepInput("write the first file", "detail", ["one.txt"], "check one", "standard", ParallelGroup: "pair"),
            new PlanStepInput("write the second file", "detail", ["two.txt"], "check two", "light", ParallelGroup: "pair")
        ])).Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
        PlanRunner runner = Runner(agent, verify, workerWorkspaces: workers, fleetOptions: options, healthMonitor: health);
        return (runner, plan);
    }

    private static FleetNodeConfig WorkerNode(string name, string tier) =>
        new(name, $"http://{name}.example.test/v1", "m", "worker", tier,
            Workspace: new FleetWorkerWorkspaceConfig($"{name}.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));

    private FakeStepAgent WritesOwnFile() => new((prompt, _, _) =>
    {
        string name = prompt.Contains("write the second file", StringComparison.Ordinal) ? "two.txt" : "one.txt";
        File.WriteAllText(Path.Combine(ProjectDirectory, name), "content " + Guid.NewGuid());
        return Task.FromResult("Wrote " + name);
    });

    private static Task<bool> RunParallelGroupDirectly(PlanRunner runner, PlanRecord plan, CancellationToken cancellationToken) =>
        runner.ParallelGroups.RunGroupAsync(plan, plan.Steps, cancellationToken);

    private static void AssertEachSessionDisposedOnceAndNeverUsedAfterDispose(CountedWorkerManager workers)
    {
        Assert.NotEmpty(workers.Sessions);
        foreach (CountedWorkerSession session in workers.Sessions)
        {
            Assert.True(session.DisposeCalls == 1,
                $"Worker session of step {session.StepId} on {session.Machine} was disposed {session.DisposeCalls} times; expected exactly once.");
            Assert.True(session.UsesAfterDispose == 0,
                $"Worker session of step {session.StepId} on {session.Machine} was used {session.UsesAfterDispose} times after it was disposed.");
        }
    }

    [Fact]
    public async Task Parallel_first_attempt_sessions_are_disposed_once_when_their_checks_pass()
    {
        var workers = new CountedWorkerManager();
        (PlanRunner runner, PlanRecord plan) = ParallelWorkerGroup(Pass, WritesOwnFile(), workers);

        Assert.True(await RunParallelGroupDirectly(runner, plan, CancellationToken.None));

        Assert.Equal(2, workers.Sessions.Count);
        AssertEachSessionDisposedOnceAndNeverUsedAfterDispose(workers);
    }

    [Fact]
    public async Task A_parallel_first_attempt_whose_check_fails_is_disposed_and_its_retry_stages_a_fresh_session()
    {
        int checksOfStepOne = 0;
        var workers = new CountedWorkerManager();
        (PlanRunner runner, PlanRecord plan) = ParallelWorkerGroup(
            command => command == "check one" && checksOfStepOne++ == 0 ? Fail(command) : Pass(command), WritesOwnFile(), workers);

        await RunParallelGroupDirectly(runner, plan, CancellationToken.None);

        // Step 1 failed its first check, so its retry ran in its own conversation on a session of its own.
        Assert.True(workers.Sessions.Count(session => session.StepId == 1) >= 2);
        AssertEachSessionDisposedOnceAndNeverUsedAfterDispose(workers);
    }

    [Fact]
    public async Task A_parallel_group_whose_attempt_throws_disposes_the_session_of_the_attempt_that_finished()
    {
        var workers = new CountedWorkerManager();
        (PlanRunner runner, PlanRecord plan) = ParallelWorkerGroup(Pass, new SecondConversationFails(WritesOwnFile()), workers);

        // The second conversation cannot be opened: the error is raised after the first attempt's check has run.
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunParallelGroupDirectly(runner, plan, CancellationToken.None));

        Assert.Single(workers.Sessions);
        AssertEachSessionDisposedOnceAndNeverUsedAfterDispose(workers);
    }

    [Fact]
    public async Task A_parallel_group_cancelled_while_an_attempt_is_finishing_disposes_the_other_attempts_session()
    {
        var workers = new CountedWorkerManager();
        using var cancellation = new CancellationTokenSource();
        var agent = new FakeStepAgent(async (prompt, _, _) =>
        {
            if (prompt.Contains("write the second file", StringComparison.Ordinal))
            {
                // Cancel only once step 1 has synced its work, so its attempt has finished before the group is cancelled.
                await workers.StepOneSynced.Task;
                await Task.Delay(100);
                cancellation.Cancel();
                throw new OperationCanceledException(cancellation.Token);
            }

            File.WriteAllText(Path.Combine(ProjectDirectory, "one.txt"), "content " + Guid.NewGuid());
            return "Wrote one.txt";
        });
        (PlanRunner runner, PlanRecord plan) = ParallelWorkerGroup(Pass, agent, workers);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunParallelGroupDirectly(runner, plan, cancellation.Token));

        // Step 2's own session belongs to the attempt that was cancelled inside its model call, which is not the group's to dispose.
        CountedWorkerSession finished = Assert.Single(workers.Sessions, session => session.StepId == 1);
        Assert.Equal(1, finished.DisposeCalls);
        Assert.Equal(0, finished.UsesAfterDispose);
    }

    [Fact]
    public async Task A_parallel_first_attempt_parked_for_an_environment_problem_disposes_its_session()
    {
        var workers = new CountedWorkerManager();
        (PlanRunner runner, PlanRecord plan) = ParallelWorkerGroup(
            command => command == "check one"
                ? "Blocked by unattended plan policy: the command needs a capability this run does not allow."
                : Pass(command),
            WritesOwnFile(), workers);

        await RunParallelGroupDirectly(runner, plan, CancellationToken.None);

        Assert.True(workers.Sessions.Count >= 2);
        AssertEachSessionDisposedOnceAndNeverUsedAfterDispose(workers);
    }
}
