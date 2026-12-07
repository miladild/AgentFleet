using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsBasics : PlanRunnerTestBase
{
    [Fact]
    public async Task The_computer_is_kept_awake_while_a_plan_runs_and_released_after()
    {
        PlanRecord plan = ApprovedPlan(Step("one"), Step("two"));
        var guard = new CountingSleepGuard();

        await Runner(FakeStepAgent.Replying(), Pass, sleepGuard: guard).RunPlanAsync(plan.Id, default);

        Assert.Equal(1, guard.Held);
        Assert.Equal(1, guard.Released);
    }
    [Fact]
    public async Task A_step_that_times_out_is_still_checked_because_the_work_may_be_done()
    {
        // The step names no file, so what is under test is only that the check runs after the timeout (a step that names
        // files and changed none is not accepted on a passing check, whatever stopped the model).
        PlanRecord plan = ApprovedPlan(new PlanStepInput("slow", "detail of slow", [], "dotnet build", null));
        var agent = new FakeStepAgent(async (_, _, ct) => { await Task.Delay(Timeout.Infinite, ct); return string.Empty; });

        await Runner(agent, Pass, TimeSpan.FromMilliseconds(150)).RunPlanAsync(plan.Id, default);

        Assert.Single(agent.Calls);
        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task A_resumed_plan_skips_finished_steps_and_retries_ones_left_running_or_failed()
    {
        PlanRecord plan = ApprovedPlan(Step("one"), Step("two"), Step("three"));
        Store.Update(plan.Id, p => p with
        {
            Status = PlanStatus.Running,
            Steps = p.Steps.Select(s => s.Id switch
            {
                1 => s with { Status = StepStatus.Done, Note = "was done" },
                2 => s with { Status = StepStatus.Running },
                _ => s with { Status = StepStatus.Failed }
            }).ToList()
        });
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        Assert.Equal(2, agent.Calls.Count);
        Assert.Contains("(2 of 3): two", agent.Calls[0].Prompt);
        Assert.Contains("was done", agent.Calls[0].Prompt);
        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Theory]
    [InlineData(PlanStatus.AwaitingApproval)]
    [InlineData(PlanStatus.Rejected)]
    [InlineData(PlanStatus.Done)]
    [InlineData(PlanStatus.Blocked)]
    public async Task A_plan_that_is_not_approved_or_running_is_left_alone(string status)
    {
        PlanRecord plan = NewPlan(Step("x"));
        Store.Update(plan.Id, p => p with { Status = status });
        FakeStepAgent agent = FakeStepAgent.Replying();

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        Assert.Empty(agent.Calls);
        Assert.Equal(status, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task Stopping_a_running_plan_cancels_the_step_and_blocks_it_with_a_note()
    {
        PlanRecord plan = ApprovedPlan(Step("long running"), Step("later"));
        var started = new TaskCompletionSource();
        var agent = new FakeStepAgent(async (_, _, ct) => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return string.Empty; });
        PlanRunner runner = Runner(agent, Pass);

        Task run = runner.RunPlanAsync(plan.Id, default);
        await started.Task;
        Assert.True(runner.Stop(plan.Id));
        await run;

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(StepStatus.Pending, after.Steps[0].Status);
        Assert.Equal("Stopped by the user.", after.Steps[0].Note);
        Assert.Equal(StepStatus.Pending, after.Steps[1].Status);
    }

    [Fact]
    public void Stopping_a_queued_plan_blocks_it_and_stopping_a_plan_that_is_not_running_is_refused()
    {
        PlanRecord queued = ApprovedPlan(Step("x"));
        PlanRecord waiting = NewPlan(Step("y"));
        PlanRunner runner = Runner(FakeStepAgent.Replying(), Pass);

        Assert.True(runner.Stop(queued.Id));
        Assert.Equal(PlanStatus.Blocked, Store.Get(queued.Id)!.Status);
        Assert.False(runner.Stop(waiting.Id));
        Assert.False(runner.Stop(new string('0', 32)));
    }

    [Fact]
    public void The_closing_sentence_becomes_the_note_without_the_via_footer_on_one_line_and_capped()
    {
        Assert.Equal("Made it.", RunText.Summarize("Made it.\n\n_— via hub_"));
        Assert.Equal("a b", RunText.Summarize("a\nb"));
        Assert.Equal(string.Empty, RunText.Summarize(string.Empty));
        string capped = RunText.Summarize(new string('x', 500));
        Assert.True(capped.Length <= 303);
        Assert.EndsWith("...", capped);
    }

    [Fact]
    public async Task Approving_a_plan_raises_the_event_the_runner_listens_for_exactly_once()
    {
        PlanRecord plan = NewPlan(Step("x"));
        var approvals = new List<string>();
        Store.Approved += approvals.Add;

        Store.Approve(plan.Id, autoRetries: 0);
        Store.Approve(plan.Id, autoRetries: 0);

        Assert.Equal([plan.Id], approvals);
        await Task.CompletedTask;
    }
}
