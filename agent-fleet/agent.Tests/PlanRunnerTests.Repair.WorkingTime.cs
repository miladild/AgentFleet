using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsRepair : PlanRunnerTestBase
{
    [Fact]
    public async Task A_step_that_keeps_getting_closer_is_not_stopped_at_the_old_forty_five_minutes()
    {
        // On a slow machine a round takes twenty minutes. The step goes from four failing to three to two to done in eighty:
        // the default working time (a backstop of hours, no longer forty-five minutes) does not cut it off while it improves.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        string[] writes = ["broke it", "three", "one", "fixed"];
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            now += TimeSpan.FromMinutes(20);
            File.WriteAllText(SourceFile, writes[Math.Min(calls++, writes.Length - 1)]);
            return Task.FromResult("Worked.");
        });

        await RepairRunner(agent, _ => ChecksOf(File.ReadAllText(SourceFile)), utcNow: () => now).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(4, agent.Calls.Count);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepTimeLimit);
        Assert.Equal(TimeSpan.FromHours(4), PlanRunnerOptions.DefaultStepClock);
    }

    [Fact]
    public async Task A_step_stops_when_its_working_time_is_used_up_and_leaves_the_project_at_its_best_state()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        string[] writes = ["three", "one", "two"];
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            now += TimeSpan.FromMinutes(20); // each model call takes twenty minutes
            File.WriteAllText(SourceFile, writes[Math.Min(calls++, writes.Length - 1)]);
            return Task.FromResult("Worked.");
        });

        await RepairRunner(agent, _ => ChecksOf(File.ReadAllText(SourceFile)), utcNow: () => now, stepClock: TimeSpan.FromMinutes(45))
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(3, agent.Calls.Count); // 20, 40 and 60 minutes: the fourth round never starts
        PlanRunEvent limit = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepTimeLimit);
        Assert.Contains("used its 45 minutes of working time (60 minutes of model calls and checks)", limit.Detail);
        Assert.Contains("retrying the step gives it a fresh clock", limit.Detail);
        Assert.Contains("best round", limit.Detail);
        Assert.Equal([1200, 1200, 1200], after.Events!.Where(runEvent => runEvent.Kind == RunEventKind.RoundClassified).Select(runEvent => runEvent.DurationSeconds));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.PlanBlocked);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
    }

    [Fact]
    public async Task The_working_time_already_used_survives_a_restart()
    {
        File.WriteAllText(SourceFile, "old");
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        for (int round = 1; round <= 2; round++)
        {
            Store.AddEvent(plan.Id,
                RunEvents.ForStep(1, 1, "standard", RunEventKind.RoundClassified, "Round classified.")
                    with { Node = "worker-a", ModelNode = "worker-a", FailureClass = "CodeProgress", FailureSignature = $"t{round}", FailureSignatureSize = 1, FilesChanged = 1, ToolCalls = 3, EditToolCalled = true, Rung = 1, Round = round, ChangedFiles = ["a.cs"], DurationSeconds = 25 * 60 });
        }

        Store.Update(plan.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Failed, Attempts = 1 }).ToList()
        });
        var agent = new FakeStepAgent((_, _, _) => Task.FromResult("Should not be asked."));

        await RepairRunner(agent, _ => FailWith("t1"), stepClock: TimeSpan.FromMinutes(45)).RunPlanAsync(plan.Id, default);

        Assert.Empty(agent.Calls);
        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Contains("(50 minutes of model calls and checks)", Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepTimeLimit).Detail);
    }

    [Fact]
    public async Task A_model_call_is_stopped_when_the_steps_working_time_runs_out_not_twenty_minutes_later()
    {
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        var agent = new FakeStepAgent(async (_, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return string.Empty;
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await RepairRunner(agent, _ => FailWith("t1"), stepClock: TimeSpan.FromMilliseconds(700)).RunPlanAsync(plan.Id, default);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"took {watch.Elapsed}");
        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Contains("because the step's working time ran out", Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.TimedOut).Detail);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepTimeLimit);
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Single(agent.Calls);
    }

    [Fact]
    public async Task A_model_call_never_outlives_the_plans_run_deadline()
    {
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        // Real time: long enough that the call has started before it is over, also while the rest of the suite keeps the computer busy.
        Store.Update(plan.Id, current => current with { RunDeadlineUtc = DateTimeOffset.UtcNow.AddSeconds(5) });
        var agent = new FakeStepAgent(async (_, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return string.Empty;
        });
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await RepairRunner(agent, _ => FailWith("t1")).RunPlanAsync(plan.Id, default);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"took {watch.Elapsed}");
        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Contains("because the plan's run deadline arrived", Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.TimedOut).Detail);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.RunDeadlineExceeded);
        Assert.Equal(PlanStatus.Blocked, after.Status);
    }
}
