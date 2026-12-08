namespace AgentFleet.Tests;

public sealed partial class PlanToolsTests : PlanTestBase
{
    [Fact]
    public async Task No_step_can_be_completed_before_approval()
    {
        PlanRecord plan = NewPlan(Step("a"));

        string reply = (await Tools(Pass).Completion.TryCompleteStepAsync(plan.Id, 1, null, default)).Message;

        Assert.StartsWith("Error", reply);
        Assert.Contains("approval", reply);
        Assert.Equal(StepStatus.Pending, Store.Get(plan.Id)!.Steps[0].Status);
    }

    [Fact]
    public async Task A_step_is_done_only_when_its_own_verify_command_passes()
    {
        PlanRecord plan = Approved(Step("a", verify: "dotnet build"), Step("b", verify: "dotnet test"));
        var ran = new List<string>();
        PlanTools tools = Tools(command => { ran.Add(command); return Pass(command); });

        string reply = (await tools.Completion.TryCompleteStepAsync(plan.Id, 1, "built fine", default)).Message;

        Assert.Equal(["dotnet build"], ran);
        Assert.Contains("verified and marked done", reply);
        Assert.Contains("Next: step 2", reply);
        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(StepStatus.Done, after.Steps[0].Status);
        Assert.Equal("built fine", after.Steps[0].Note);
        Assert.Equal(PlanStatus.Running, after.Status);
    }

    [Fact]
    public async Task A_failing_verify_leaves_the_step_open_and_shows_the_output()
    {
        PlanRecord plan = Approved(Step("a"));
        PlanTools tools = Tools(Fail);

        string first = (await tools.Completion.TryCompleteStepAsync(plan.Id, 1, null, default)).Message;
        string second = (await tools.Completion.TryCompleteStepAsync(plan.Id, 1, null, default)).Message;

        Assert.Contains("NOT done", first);
        Assert.Contains("CS1002", first);
        Assert.Contains("NOT done", second);
        PlanStep step = Store.Get(plan.Id)!.Steps[0];
        Assert.Equal(StepStatus.Failed, step.Status);
        // Attempts are counted by the runner when an attempt starts (see PlanRunnerTests), not by the check.
        Assert.Equal(0, step.Attempts);
    }

    [Fact]
    public async Task A_failed_step_can_be_retried_and_then_pass()
    {
        PlanRecord plan = Approved(Step("a"));
        bool fix = false;
        PlanTools tools = Tools(command => fix ? Pass(command) : Fail(command));

        await tools.Completion.TryCompleteStepAsync(plan.Id, 1, null, default);
        fix = true;
        string reply = (await tools.Completion.TryCompleteStepAsync(plan.Id, 1, null, default)).Message;

        Assert.Contains("marked done", reply);
        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task Steps_must_be_completed_in_order()
    {
        PlanRecord plan = Approved(Step("a"), Step("b"));

        string reply = (await Tools(Pass).Completion.TryCompleteStepAsync(plan.Id, 2, null, default)).Message;

        Assert.Contains("step 1", reply);
        Assert.Contains("depends on it", reply);
        Assert.Equal(StepStatus.Pending, Store.Get(plan.Id)!.Steps[1].Status);
    }

    [Fact]
    public async Task A_step_without_a_verify_command_is_done_but_says_nothing_was_checked()
    {
        PlanRecord plan = Approved(Step("a", verify: null));

        string reply = (await Tools(_ => throw new InvalidOperationException("must not run")).Completion.TryCompleteStepAsync(plan.Id, 1, null, default)).Message;

        Assert.Contains("nothing was checked", reply);
        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task Finishing_the_last_step_completes_the_plan()
    {
        PlanRecord plan = Approved(Step("a"), Step("b"));
        PlanTools tools = Tools(Pass);

        await tools.Completion.TryCompleteStepAsync(plan.Id, 1, null, default);
        string last = (await tools.Completion.TryCompleteStepAsync(plan.Id, 2, null, default)).Message;

        Assert.Contains("All steps are done", last);
        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
    }

    [Fact]
    public async Task Bad_ids_and_step_numbers_are_reported()
    {
        PlanRecord plan = Approved(Step("a"));
        PlanTools tools = Tools(Pass);

        Assert.Contains("no plan", (await tools.Completion.TryCompleteStepAsync("nope", 1, null, default)).Message);
        Assert.Contains("no step 9", (await tools.Completion.TryCompleteStepAsync(plan.Id, 9, null, default)).Message);
    }
}
