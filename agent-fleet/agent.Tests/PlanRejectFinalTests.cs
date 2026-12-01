using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// A rejected plan stays rejected and a done plan stays done: a later write from the runner, the step tools or the reject
// route cannot move either of them back to running, blocked or done. A plan the runner still holds cannot be rejected.
public sealed class PlanRejectFinalTests : PlanTestBase
{
    private PlanRecord Put(string planStatus, string stepStatus) =>
        Store.Update(NewPlan(Step("one")).Id, current => current with
        {
            Status = planStatus,
            Steps = [current.Steps[0] with { Status = stepStatus }]
        })!;

    private PlanRunner RunnerWithoutWork() =>
        new PlanRunnerBuilder(Store).WithAgent(new FakeStepAgent((_, _, _) => Task.FromResult("unused"))).Build();

    private static int StatusCodeOf(IResult result) => ((IStatusCodeHttpResult)result).StatusCode ?? 0;

    [Fact]
    public void A_rejected_plan_stays_rejected_when_the_runner_parks_a_step()
    {
        PlanRecord blocked = Put(PlanStatus.Blocked, StepStatus.Running);
        Store.Reject(blocked.Id);
        Store.Update(blocked.Id, plan => plan with { AutoRetries = 0 });
        var parking = new StepParking(Store, NullLogger.Instance, new PlanRunnerServices(), new PlanRunnerClock(),
            new PlanRunContexts(Store, null), new PlanRunnerOptions());
        PlanRecord latest = Store.Get(blocked.Id)!;

        parking.ParkStep(latest, latest.Steps[0], "Parked for the test.", ParkCause.CheckKeptFailing);

        Assert.Equal(PlanStatus.Rejected, Store.Get(blocked.Id)!.Status);
    }

    [Fact]
    public void A_rejected_plan_stays_rejected_when_its_last_step_is_committed_as_done()
    {
        PlanRecord blocked = Put(PlanStatus.Blocked, StepStatus.Running);
        Store.Reject(blocked.Id);
        var tools = new PlanTools(Store, TestDoubles.Valid, (_, _, _) => Task.FromResult("ok"));

        tools.CommitStepDone(blocked.Id, 1, "finished");

        PlanRecord stored = Store.Get(blocked.Id)!;
        Assert.Equal(PlanStatus.Rejected, stored.Status);
        Assert.Equal(StepStatus.Done, stored.Steps[0].Status);
    }

    [Fact]
    public void A_write_keeps_a_done_plan_done_but_still_applies_its_step_changes()
    {
        PlanRecord done = Put(PlanStatus.Done, StepStatus.Done);

        PlanRecord? after = Store.Update(done.Id, current => current with
        {
            Status = PlanStatus.Running,
            Steps = [current.Steps[0] with { Note = "written later" }]
        });

        Assert.Equal(PlanStatus.Done, after!.Status);
        PlanRecord stored = Store.Get(done.Id)!;
        Assert.Equal(PlanStatus.Done, stored.Status);
        Assert.Equal("written later", stored.Steps[0].Note);
    }

    [Fact]
    public void Rejecting_a_running_plan_answers_409_and_leaves_it_running()
    {
        PlanRecord running = Put(PlanStatus.Running, StepStatus.Running);

        IResult result = PlanEndpoints.RejectPlan(Store, RunnerWithoutWork(), running.Id);

        Assert.Equal(StatusCodes.Status409Conflict, StatusCodeOf(result));
        Assert.Equal(PlanStatus.Running, Store.Get(running.Id)!.Status);
    }

    [Fact]
    public async Task Rejecting_a_blocked_plan_that_the_run_queue_still_holds_answers_409()
    {
        PlanRecord plan = Store.Approve(NewPlan(Step("one")).Id)!;
        PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(new FakeStepAgent(async (_, _, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return "never";
        })).Build();
        IResult? result = null;
        runner.RunClaimed = planId =>
        {
            Store.Update(planId, current => current with { Status = PlanStatus.Blocked });
            result = PlanEndpoints.RejectPlan(Store, runner, planId);
            Assert.True(runner.Stop(planId));
        };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        await runner.RunPlanAsync(plan.Id, limit.Token);

        Assert.Equal(StatusCodes.Status409Conflict, StatusCodeOf(result!));
        Assert.Equal(PlanStatus.Blocked, Store.Get(plan.Id)!.Status);
    }
}
