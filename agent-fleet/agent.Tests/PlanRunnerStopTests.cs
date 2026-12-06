namespace AgentFleet.Tests;

// What a shutdown does to a plan whose model call is in flight. These tests pin the current behaviour so the runner can later be
// moved under the host's own start and stop without changing what a restart finds on disk; they do not say it is the intended design.
public sealed class PlanRunnerStopTests : PlanTestBase
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    // The first model call waits until the stop token reaches it, and says when it started. Later calls answer at once.
    private sealed class BlockingAgent
    {
        private int _calls;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls => Volatile.Read(ref _calls);

        public FakeStepAgent Agent { get; }

        public BlockingAgent(bool blockFirstCall)
        {
            Agent = new FakeStepAgent(async (_, _, token) =>
            {
                int number = Interlocked.Increment(ref _calls);
                if (blockFirstCall && number == 1)
                {
                    Started.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }

                return "Did the work.";
            });
        }
    }

    private PlanRunner RunnerFor(IStepAgent agent) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(TestDoubles.Pass).WithoutDelays().Build();

    private PlanRecord ApprovedPlan(params PlanStepInput[] steps)
    {
        PlanRecord plan = NewPlan(steps);
        return Store.Approve(plan.Id, autoRetries: 0, review: PlanSecondOpinion.Off)!;
    }

    private async Task WaitUntilReleased(string planId)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < Bound)
        {
            using FileStream? lease = Store.TryAcquireRunLease(planId);
            if (lease is not null)
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail("The run still held its lease after the stop.");
    }

    private static async Task<T> Within<T>(Task<T> task)
    {
        Task finished = await Task.WhenAny(task, Task.Delay(Bound));
        Assert.Same(task, finished);
        return await task;
    }

    [Fact]
    public async Task A_stop_during_a_model_call_ends_the_run_at_once_with_a_cancellation_and_no_other_error()
    {
        PlanRecord plan = ApprovedPlan(Step("first"));
        var blocking = new BlockingAgent(blockFirstCall: true);
        PlanRunner runner = RunnerFor(blocking.Agent);
        using var shutdown = new CancellationTokenSource();

        Task run = runner.RunPlanAsync(plan.Id, shutdown.Token);
        await Within(blocking.Started.Task.ContinueWith(_ => true, TaskScheduler.Default));
        shutdown.Cancel();

        // RunPlanAsync lets the shutdown cancellation out; the worker loop is what swallows it.
        await Within(run.ContinueWith(finished => finished, TaskScheduler.Default));
        Assert.True(run.IsCanceled || run.IsCompletedSuccessfully, "The run must end by cancellation (or quietly), not fault.");
        Assert.False(runner.IsRunning(plan.Id));
    }

    [Fact]
    public async Task The_worker_loop_started_by_Start_lets_go_of_the_plan_after_a_stop_and_does_not_fault()
    {
        PlanRecord plan = ApprovedPlan(Step("first"));
        var blocking = new BlockingAgent(blockFirstCall: true);
        PlanRunner runner = RunnerFor(blocking.Agent);
        using var shutdown = new CancellationTokenSource();
        var unobserved = new List<Exception>();
        void Record(object? _, UnobservedTaskExceptionEventArgs args) => unobserved.Add(args.Exception);
        TaskScheduler.UnobservedTaskException += Record;
        try
        {
            runner.Start(shutdown.Token);
            await Within(blocking.Started.Task.ContinueWith(_ => true, TaskScheduler.Default));
            Assert.True(runner.IsRunning(plan.Id));

            shutdown.Cancel();
            await WaitUntilReleased(plan.Id);
            Assert.False(runner.IsRunning(plan.Id));

            GC.Collect();
            GC.WaitForPendingFinalizers();
            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Record;
        }
    }

    [Fact]
    public async Task A_stop_leaves_the_plan_running_and_the_step_not_done_with_no_stopped_or_failed_mark()
    {
        PlanRecord plan = ApprovedPlan(Step("first"), Step("second"));
        var blocking = new BlockingAgent(blockFirstCall: true);
        PlanRunner runner = RunnerFor(blocking.Agent);
        using var shutdown = new CancellationTokenSource();

        Task run = runner.RunPlanAsync(plan.Id, shutdown.Token);
        await Within(blocking.Started.Task.ContinueWith(_ => true, TaskScheduler.Default));
        shutdown.Cancel();
        await Within(run.ContinueWith(finished => finished, TaskScheduler.Default));

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Running, after.Status);
        Assert.NotEqual(StepStatus.Done, after.Steps[0].Status);
        Assert.Equal(StepStatus.Pending, after.Steps[1].Status);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind is RunEventKind.Stopped or RunEventKind.StepDone);
        Assert.Equal(1, after.Steps[0].Attempts);
    }

    private static PlanStepInput SafeStep(string title) => new(title, "detail of " + title, ["a.cs"], "dotnet build", null, RetrySafe: true);

    [Fact]
    public async Task A_step_not_marked_safe_to_replay_that_was_cut_off_by_a_stop_blocks_the_plan_on_the_next_start_without_a_model_call()
    {
        PlanRecord plan = ApprovedPlan(Step("first"), Step("second"));
        var blocking = new BlockingAgent(blockFirstCall: true);
        using (var shutdown = new CancellationTokenSource())
        {
            Task run = RunnerFor(blocking.Agent).RunPlanAsync(plan.Id, shutdown.Token);
            await Within(blocking.Started.Task.ContinueWith(_ => true, TaskScheduler.Default));
            shutdown.Cancel();
            await Within(run.ContinueWith(finished => finished, TaskScheduler.Default));
        }

        var second = new BlockingAgent(blockFirstCall: false);
        using var limit = new CancellationTokenSource(Bound);
        await RunnerFor(second.Agent).RunPlanAsync(plan.Id, limit.Token);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(0, second.Calls);
        Assert.Contains("not marked safe to replay after a backend restart", after.Steps[0].Note, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_new_runner_over_the_same_store_resumes_the_stopped_plan_and_finishes_it_without_counting_a_step_twice()
    {
        PlanRecord plan = ApprovedPlan(SafeStep("first"), SafeStep("second"));
        var blocking = new BlockingAgent(blockFirstCall: true);
        using (var shutdown = new CancellationTokenSource())
        {
            Task run = RunnerFor(blocking.Agent).RunPlanAsync(plan.Id, shutdown.Token);
            await Within(blocking.Started.Task.ContinueWith(_ => true, TaskScheduler.Default));
            shutdown.Cancel();
            await Within(run.ContinueWith(finished => finished, TaskScheduler.Default));
        }

        var second = new BlockingAgent(blockFirstCall: false);
        PlanRunner restarted = RunnerFor(second.Agent);
        using var limit = new CancellationTokenSource(Bound);
        restarted.Start(limit.Token);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < Bound && Store.Get(plan.Id)!.Status is not (PlanStatus.Done or PlanStatus.Blocked))
        {
            await Task.Delay(25);
        }

        await WaitUntilReleased(plan.Id);
        limit.Cancel();

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.All(after.Steps, step => Assert.Equal(StepStatus.Done, step.Status));
        // The interrupted first step is run again once and the second step once: two model calls, not three.
        Assert.Equal(2, second.Calls);
        Assert.Equal(1, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.StepDone && runEvent.StepId == 1));
        Assert.Equal(1, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.StepDone && runEvent.StepId == 2));
        Assert.True(after.Steps[0].Attempts <= 2, $"The first step counted {after.Steps[0].Attempts} attempts.");
        Assert.Equal(1, after.Steps[1].Attempts);
    }
}
