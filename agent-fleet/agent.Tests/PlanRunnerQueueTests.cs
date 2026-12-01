namespace AgentFleet.Tests;

// The queue behind Start: one plan that ends badly must not keep the plans after it from running.
public sealed partial class PlanRunnerTests
{
    private PlanRecord QueuePlan(string title)
    {
        PlanRecord plan = Store.Create(new PlanDraft(title, "Make the project work", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [new PlanStepInput("Run the project", "Make it work", [], "npm run build", "standard")]));
        return Store.Approve(plan.Id, autoRetries: 0, review: PlanSecondOpinion.Off)!;
    }

    private async Task<string> StatusWhen(string planId, Func<string, bool> reached)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30) && !reached(Store.Get(planId)!.Status))
        {
            await Task.Delay(50);
        }

        return Store.Get(planId)!.Status;
    }

    // The run holds a lock file until it has finished its last writes.
    private async Task WaitUntilReleased(string planId)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            using FileStream? lease = Store.TryAcquireRunLease(planId);
            if (lease is not null)
            {
                return;
            }

            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task A_cancellation_that_is_not_a_shutdown_does_not_stop_the_queue()
    {
        WriteProject(BuildOnly);
        PlanRecord[] plans = [QueuePlan("One"), QueuePlan("Two")];
        PlanRunner runner = RepairRunner(new FakeStepAgent((_, _, _) => Task.FromResult("Did the work.")), command => Pass(command));
        string? cancelled = null;
        // Whichever plan the queue takes first.
        runner.RunClaimed = planId =>
        {
            if (cancelled is null)
            {
                cancelled = planId;
                throw new OperationCanceledException("Something inside this run was cancelled on its own.");
            }
        };
        using var shutdown = new CancellationTokenSource();

        runner.Start(shutdown.Token);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (cancelled is null && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(50);
        }

        PlanRecord next = plans.Single(plan => plan.Id != cancelled);
        string nextStatus = await StatusWhen(next.Id, status => status is PlanStatus.Done or PlanStatus.Blocked);
        await WaitUntilReleased(next.Id);
        shutdown.Cancel();
        Assert.Equal(PlanStatus.Done, nextStatus);
        Assert.Equal(PlanStatus.Blocked, Store.Get(cancelled!)!.Status);
    }

    [Fact]
    public async Task A_stop_pressed_as_the_run_begins_is_kept()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = QueuePlan("Stopped at once");
        var agent = new FakeStepAgent(async (_, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return "never";
        });
        PlanRunner runner = RepairRunner(agent, command => Pass(command));
        runner.RunClaimed = planId => Assert.True(runner.Stop(planId));
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await runner.RunPlanAsync(plan.Id, limit.Token);

        Assert.False(limit.IsCancellationRequested);
        PlanRecord stopped = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, stopped.Status);
        Assert.Contains(stopped.Events!, e => e.Kind == RunEventKind.Stopped && e.Detail == "Stopped by the user.");
    }
}
