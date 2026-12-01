namespace AgentFleet.Tests;

// The once-per-attempt rounds are looked up with RoundWritten. A round counts for an attempt only after the step's last fresh start:
// a user's retry of the step, an automatic retry, or approving a blocked plan again. A backend restart with no retry is not one.
public sealed class PlanRoundWrittenTests : PlanTestBase
{
    private const string DebugKind = "debug-output";

    private PlanRecord Put(PlanRecord plan, string status, params (int StepId, string StepStatus)[] steps) =>
        Store.Update(plan.Id, current => current with
        {
            Status = status,
            Steps = current.Steps.Select(step => step with
            {
                Status = steps.FirstOrDefault(s => s.StepId == step.Id) is { StepStatus: { } named } ? named : step.Status
            }).ToList()
        })!;

    private void WriteRound(PlanRecord plan, int stepId, int attempt) =>
        Store.AddEvent(plan.Id, RunEvents.ForStep(stepId, attempt, null, DebugKind, "debug round"));

    private bool Written(PlanRecord plan, int stepId, int attempt) =>
        Store.RoundWritten(plan.Id, stepId, attempt, DebugKind);

    [Fact]
    public void A_user_retry_of_the_step_starts_its_attempt_one_again_so_the_earlier_round_does_not_count()
    {
        PlanRecord plan = Put(NewPlan(Step("one"), Step("two")), PlanStatus.Blocked, (1, StepStatus.Failed));
        WriteRound(plan, 1, 1);
        Assert.True(Written(plan, 1, 1));

        Store.RetryStep(plan.Id, 1);

        Assert.False(Written(plan, 1, 1));
    }

    [Fact]
    public void An_automatic_retry_of_the_step_starts_its_attempt_one_again_so_the_earlier_round_does_not_count()
    {
        PlanRecord plan = Put(NewPlan(Step("one"), Step("two")), PlanStatus.Blocked, (1, StepStatus.Failed));
        WriteRound(plan, 1, 1);
        Assert.True(Written(plan, 1, 1));

        Store.RetryStepAutomatically(plan.Id, 1, "Retried by the runner");

        Assert.False(Written(plan, 1, 1));
    }

    [Fact]
    public void Approving_a_blocked_plan_again_starts_the_step_s_attempt_one_again_so_the_earlier_round_does_not_count()
    {
        PlanRecord plan = Put(NewPlan(Step("one"), Step("two")), PlanStatus.Blocked, (1, StepStatus.Parked));
        WriteRound(plan, 1, 1);
        Assert.True(Written(plan, 1, 1));

        Store.Approve(plan.Id);

        Assert.False(Written(plan, 1, 1));
    }

    [Fact]
    public void With_no_retry_the_earlier_round_still_counts_for_its_attempt()
    {
        PlanRecord plan = NewPlan(Step("one"), Step("two"));
        WriteRound(plan, 1, 1);

        Assert.True(Written(plan, 1, 1));
        Assert.False(Written(plan, 1, 2));
    }

    [Fact]
    public void A_round_written_after_the_retry_counts_for_its_attempt()
    {
        PlanRecord plan = Put(NewPlan(Step("one"), Step("two")), PlanStatus.Blocked, (1, StepStatus.Failed));
        WriteRound(plan, 1, 1);
        Store.RetryStep(plan.Id, 1);

        WriteRound(plan, 1, 1);

        Assert.True(Written(plan, 1, 1));
    }

    [Fact]
    public void A_retry_of_another_step_does_not_reset_this_step()
    {
        PlanRecord plan = Put(NewPlan(Step("one"), Step("two")), PlanStatus.Blocked, (1, StepStatus.Done), (2, StepStatus.Failed));
        WriteRound(plan, 1, 1);

        Store.RetryStep(plan.Id, 2);

        Assert.True(Written(plan, 1, 1));
    }
}
