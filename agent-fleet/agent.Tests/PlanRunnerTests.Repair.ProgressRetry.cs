namespace AgentFleet.Tests;

/// <summary>
/// The automatic retry follows progress: a pass that ends with fewer failing checks at its best round than the pass before earns
/// one extra retry (at most two per step), a flat or rising count parks the step as before, and the event says why.
/// </summary>
public sealed partial class PlanRunnerTestsRepair : PlanRunnerTestBase
{
    // Approves a one-step plan with the given number of automatic retries.
    private PlanRecord PlanWithRetries(int autoRetries, string scope = PlanRecoveryScope.WorkerOnly)
    {
        PlanRecord plan = Store.Create(TestPlans.Draft("Progress", "Fix the widget", ProjectDirectory,
            [Step("fix the widget", "dotnet build", "standard")]));
        return Store.Approve(plan.Id, recoveryScope: scope, autoRetries: autoRetries, review: PlanSecondOpinion.Off)!;
    }

    // Runs the plan with a worker that edits a file every call. The check prints failingPerPass[n] failing tests in pass n (pass 0 is
    // the first one, a new pass starts at each automatic retry) and passes once the list is used up.
    private async Task<(PlanRecord Plan, int ModelCalls)> RunWithFailuresPerPass(int autoRetries, params int[] failingPerPass)
    {
        PlanRecord plan = PlanWithRetries(autoRetries);
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, $"try {++calls}");
            return Task.FromResult("Worked on it.");
        }, toolCalls: 1, editToolCalled: true);

        await RepairRunner(agent, _ =>
        {
            int pass = (Store.Get(plan.Id)!.Events ?? []).Count(runEvent => runEvent.Kind == RunEventKind.StepRetried);
            return pass >= failingPerPass.Length
                ? Pass("check")
                : FailWith([.. Enumerable.Range(1, failingPerPass[pass]).Select(number => $"widget::case {number}")]);
        }, roundsPerRung: 1).RunPlanAsync(plan.Id, default);

        return (Store.Get(plan.Id)!, calls);
    }

    private static PlanRunEvent[] AutoRetriesOf(PlanRecord plan) =>
        [.. plan.Events!.Where(runEvent => runEvent.Kind == RunEventKind.StepRetried && runEvent.FailureClass == FleetPlanStore.AutoRetryClass)];

    [Fact]
    public async Task A_step_whose_failing_checks_go_down_pass_by_pass_gets_an_extra_retry_and_finishes()
    {
        (PlanRecord after, _) = await RunWithFailuresPerPass(1, 5, 4, 3);

        Assert.Equal(PlanStatus.Done, after.Status);
        PlanRunEvent[] retries = AutoRetriesOf(after);
        Assert.Equal(3, retries.Length);
        Assert.Contains("retry 1 of 1", retries[0].Detail, StringComparison.Ordinal);
        Assert.Contains("the failing checks went down from 5 to 4", retries[1].Detail, StringComparison.Ordinal);
        Assert.Contains("the failing checks went down from 4 to 3", retries[2].Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
    }

    [Fact]
    public async Task A_step_whose_failing_checks_stay_the_same_is_parked_after_its_normal_retries()
    {
        (PlanRecord after, _) = await RunWithFailuresPerPass(1, 3, 3, 3, 3);

        Assert.Equal(PlanStatus.Blocked, after.Status);
        PlanRunEvent[] retries = AutoRetriesOf(after);
        Assert.Single(retries);
        Assert.DoesNotContain("went down", retries[0].Detail, StringComparison.Ordinal);
        Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
    }

    [Fact]
    public async Task A_step_whose_failing_checks_go_up_is_parked_after_its_normal_retries()
    {
        (PlanRecord after, _) = await RunWithFailuresPerPass(1, 2, 4, 1);

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Single(AutoRetriesOf(after));
    }

    [Fact]
    public async Task At_most_two_extra_retries_are_granted_however_long_the_count_keeps_falling()
    {
        (PlanRecord after, _) = await RunWithFailuresPerPass(1, 6, 5, 4, 3, 2, 1);

        Assert.Equal(PlanStatus.Blocked, after.Status);
        PlanRunEvent[] retries = AutoRetriesOf(after);
        Assert.Equal(1 + PlanAutoRetry.MaxProgressRetries, retries.Length);
        Assert.Equal(PlanAutoRetry.MaxProgressRetries, retries.Count(retry => retry.Detail.Contains("went down", StringComparison.Ordinal)));
        Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
    }

    [Fact]
    public async Task A_plan_that_allows_no_automatic_retries_gets_none_for_progress()
    {
        (PlanRecord after, _) = await RunWithFailuresPerPass(0, 5, 4, 3);

        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(AutoRetriesOf(after));
    }

    [Fact]
    public void Counts_are_compared_pass_by_pass_and_a_hung_check_earns_nothing()
    {
        PlanRecord plan = PlanWithRetries(1);
        AddRound(plan, 5);
        AddRound(plan, 7);
        Store.AddEvent(plan.Id, RunEvents.AutomaticRetry(1, "again"));
        AddRound(plan, 4);
        AddRound(plan, 3);

        Assert.Equal((5, 3), ProgressRetry.Converging(StepPass.Of(Store.Get(plan.Id)!, 1)));

        Store.AddEvent(plan.Id, RunEvents.ForStep(1, 1, "standard", RunEventKind.CheckBounded, "A check was killed at its time limit."));

        Assert.Null(ProgressRetry.Converging(StepPass.Of(Store.Get(plan.Id)!, 1)));
    }

    [Fact]
    public void A_round_that_broke_tests_which_passed_before_earns_nothing()
    {
        PlanRecord plan = PlanWithRetries(1);
        AddRound(plan, 16);
        Store.AddEvent(plan.Id, RunEvents.AutomaticRetry(1, "again"));
        AddRound(plan, 14, broken: 14);

        Assert.Null(ProgressRetry.Converging(StepPass.Of(Store.Get(plan.Id)!, 1)));
    }

    [Fact]
    public void A_retry_by_the_user_starts_the_comparison_again()
    {
        PlanRecord plan = PlanWithRetries(1);
        AddRound(plan, 5);
        Store.AddEvent(plan.Id, RunEvents.ForStep(1, null, null, RunEventKind.StepRetried, "The user asked for this step to be tried again."));
        AddRound(plan, 2);

        Assert.Null(ProgressRetry.Converging(StepPass.Of(Store.Get(plan.Id)!, 1)));
    }

    private void AddRound(PlanRecord plan, int failing, int? broken = null) =>
        Store.AddEvent(plan.Id, RunEvents.ForStep(1, 1, "standard", RunEventKind.RoundClassified, $"Round classified: CodeProgress; signature size: {failing}.")
            with { FailureClass = "CodeProgress", FailureSignatureSize = failing, BrokenTests = broken });
}
