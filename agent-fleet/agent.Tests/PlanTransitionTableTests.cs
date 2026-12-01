namespace AgentFleet.Tests;

// The user's calls on a plan and its steps, pinned as a table: every plan status crossed with every step status, for
// each call. The rules are called directly (PlanTransitions) and the expected results are written out as data, so a
// change to where the rules live must leave every row as it is. The store-level tests at the end cover the few rules the
// store adds on top: which calls write to the run log, and that a refused call still saves the plan.
public sealed class PlanTransitionTableTests : PlanTestBase
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    // Two steps: the step acted on (id 1) in the given status, and a pending step (id 2) that keeps the plan open after a
    // skip. Every step starts with 2 attempts so that a reset to 0 is visible.
    private PlanRecord Plan(string planStatus, string stepStatus)
    {
        PlanRecord plan = NewPlan(Step("first"), Step("second"));
        return plan with
        {
            Status = planStatus,
            Steps = [plan.Steps[0] with { Status = stepStatus, Attempts = 2 }, plan.Steps[1] with { Attempts = 2 }]
        };
    }

    // Steps that carry every optional field, so a test can see which of them a call leaves alone.
    private PlanRecord DetailedPlan(string planStatus, params string[] stepStatuses)
    {
        PlanRecord plan = NewPlan(stepStatuses.Select((_, i) => Step("step " + (i + 1))).ToArray());
        return plan with
        {
            Status = planStatus,
            Steps = plan.Steps.Select((step, i) => step with
            {
                Status = stepStatuses[i],
                Attempts = 2,
                Note = "note of step " + step.Id,
                StartedUtc = Now.AddMinutes(-5),
                CompletedUtc = Now.AddMinutes(-1),
                Machine = "machine-a",
                AutoRetries = 1,
                Rescue = "rescue text",
                Review = "review text",
                RetrySafe = true
            }).ToList()
        };
    }

    private static void AssertOutcome(bool changed, PlanRecord plan, bool accepted, string planAfter, string stepAfter, int attemptsAfter)
    {
        Assert.Equal(accepted, changed);
        Assert.Equal(planAfter, plan.Status);
        Assert.Equal((stepAfter, attemptsAfter), (plan.Steps[0].Status, plan.Steps[0].Attempts));
        Assert.Equal(("pending", 2), (plan.Steps[1].Status, plan.Steps[1].Attempts));
    }

    [Theory]
    [InlineData("awaiting-approval", "pending", true, "approved", "pending", 2)]
    [InlineData("awaiting-approval", "running", true, "approved", "running", 2)]
    [InlineData("awaiting-approval", "done", true, "approved", "done", 2)]
    [InlineData("awaiting-approval", "failed", true, "approved", "failed", 2)]
    [InlineData("awaiting-approval", "parked", true, "approved", "parked", 2)]
    [InlineData("approved", "pending", false, "approved", "pending", 2)]
    [InlineData("approved", "running", false, "approved", "running", 2)]
    [InlineData("approved", "done", false, "approved", "done", 2)]
    [InlineData("approved", "failed", false, "approved", "failed", 2)]
    [InlineData("approved", "parked", false, "approved", "parked", 2)]
    [InlineData("running", "pending", false, "running", "pending", 2)]
    [InlineData("running", "running", false, "running", "running", 2)]
    [InlineData("running", "done", false, "running", "done", 2)]
    [InlineData("running", "failed", false, "running", "failed", 2)]
    [InlineData("running", "parked", false, "running", "parked", 2)]
    [InlineData("blocked", "pending", true, "approved", "pending", 2)]
    [InlineData("blocked", "running", true, "approved", "running", 0)]
    [InlineData("blocked", "done", true, "approved", "done", 2)]
    [InlineData("blocked", "failed", true, "approved", "failed", 0)]
    [InlineData("blocked", "parked", true, "approved", "pending", 0)]
    [InlineData("done", "pending", false, "done", "pending", 2)]
    [InlineData("done", "running", false, "done", "running", 2)]
    [InlineData("done", "done", false, "done", "done", 2)]
    [InlineData("done", "failed", false, "done", "failed", 2)]
    [InlineData("done", "parked", false, "done", "parked", 2)]
    [InlineData("rejected", "pending", false, "rejected", "pending", 2)]
    [InlineData("rejected", "running", false, "rejected", "running", 2)]
    [InlineData("rejected", "done", false, "rejected", "done", 2)]
    [InlineData("rejected", "failed", false, "rejected", "failed", 2)]
    [InlineData("rejected", "parked", false, "rejected", "parked", 2)]
    public void Approve_by_plan_and_step_status(string planStatus, string stepStatus, bool accepted, string planAfter, string stepAfter, int attemptsAfter)
    {
        PlanApproval result = PlanTransitions.Approve(Plan(planStatus, stepStatus), Now, retryStopped: true, null, null, null, null);

        AssertOutcome(result.Changed, result.Plan, accepted, planAfter, stepAfter, attemptsAfter);
    }

    [Theory]
    [InlineData("awaiting-approval", "pending", false, "awaiting-approval", "pending", 2)]
    [InlineData("awaiting-approval", "running", false, "awaiting-approval", "running", 2)]
    [InlineData("awaiting-approval", "done", false, "awaiting-approval", "done", 2)]
    [InlineData("awaiting-approval", "failed", false, "awaiting-approval", "failed", 2)]
    [InlineData("awaiting-approval", "parked", false, "awaiting-approval", "parked", 2)]
    [InlineData("approved", "pending", false, "approved", "pending", 2)]
    [InlineData("approved", "running", false, "approved", "running", 2)]
    [InlineData("approved", "done", false, "approved", "done", 2)]
    [InlineData("approved", "failed", false, "approved", "failed", 2)]
    [InlineData("approved", "parked", false, "approved", "parked", 2)]
    [InlineData("running", "pending", false, "running", "pending", 2)]
    [InlineData("running", "running", false, "running", "running", 2)]
    [InlineData("running", "done", false, "running", "done", 2)]
    [InlineData("running", "failed", false, "running", "failed", 2)]
    [InlineData("running", "parked", true, "running", "done", 2)]
    [InlineData("blocked", "pending", true, "blocked", "done", 2)]
    [InlineData("blocked", "running", true, "blocked", "done", 2)]
    [InlineData("blocked", "done", false, "blocked", "done", 2)]
    [InlineData("blocked", "failed", true, "blocked", "done", 2)]
    [InlineData("blocked", "parked", true, "blocked", "done", 2)]
    [InlineData("done", "pending", false, "done", "pending", 2)]
    [InlineData("done", "running", false, "done", "running", 2)]
    [InlineData("done", "done", false, "done", "done", 2)]
    [InlineData("done", "failed", false, "done", "failed", 2)]
    [InlineData("done", "parked", false, "done", "parked", 2)]
    [InlineData("rejected", "pending", false, "rejected", "pending", 2)]
    [InlineData("rejected", "running", false, "rejected", "running", 2)]
    [InlineData("rejected", "done", false, "rejected", "done", 2)]
    [InlineData("rejected", "failed", false, "rejected", "failed", 2)]
    [InlineData("rejected", "parked", false, "rejected", "parked", 2)]
    public void Skip_step_by_plan_and_step_status(string planStatus, string stepStatus, bool accepted, string planAfter, string stepAfter, int attemptsAfter)
    {
        PlanTransition result = PlanTransitions.SkipStep(Plan(planStatus, stepStatus), 1, Now);

        AssertOutcome(result.Changed, result.Plan, accepted, planAfter, stepAfter, attemptsAfter);
    }

    [Theory]
    [InlineData("awaiting-approval", "pending", false, "awaiting-approval", "pending", 2)]
    [InlineData("awaiting-approval", "running", false, "awaiting-approval", "running", 2)]
    [InlineData("awaiting-approval", "done", false, "awaiting-approval", "done", 2)]
    [InlineData("awaiting-approval", "failed", false, "awaiting-approval", "failed", 2)]
    [InlineData("awaiting-approval", "parked", false, "awaiting-approval", "parked", 2)]
    [InlineData("approved", "pending", false, "approved", "pending", 2)]
    [InlineData("approved", "running", false, "approved", "running", 2)]
    [InlineData("approved", "done", false, "approved", "done", 2)]
    [InlineData("approved", "failed", false, "approved", "failed", 2)]
    [InlineData("approved", "parked", false, "approved", "parked", 2)]
    [InlineData("running", "pending", false, "running", "pending", 2)]
    [InlineData("running", "running", false, "running", "running", 2)]
    [InlineData("running", "done", false, "running", "done", 2)]
    [InlineData("running", "failed", false, "running", "failed", 2)]
    [InlineData("running", "parked", true, "running", "pending", 0)]
    [InlineData("blocked", "pending", false, "blocked", "pending", 2)]
    [InlineData("blocked", "running", false, "blocked", "running", 2)]
    [InlineData("blocked", "done", false, "blocked", "done", 2)]
    [InlineData("blocked", "failed", true, "blocked", "pending", 0)]
    [InlineData("blocked", "parked", true, "blocked", "pending", 0)]
    [InlineData("done", "pending", false, "done", "pending", 2)]
    [InlineData("done", "running", false, "done", "running", 2)]
    [InlineData("done", "done", false, "done", "done", 2)]
    [InlineData("done", "failed", false, "done", "failed", 2)]
    [InlineData("done", "parked", false, "done", "parked", 2)]
    [InlineData("rejected", "pending", false, "rejected", "pending", 2)]
    [InlineData("rejected", "running", false, "rejected", "running", 2)]
    [InlineData("rejected", "done", false, "rejected", "done", 2)]
    [InlineData("rejected", "failed", false, "rejected", "failed", 2)]
    [InlineData("rejected", "parked", false, "rejected", "parked", 2)]
    public void Retry_step_by_plan_and_step_status(string planStatus, string stepStatus, bool accepted, string planAfter, string stepAfter, int attemptsAfter)
    {
        PlanTransition result = PlanTransitions.RetryStep(Plan(planStatus, stepStatus), 1);

        AssertOutcome(result.Changed, result.Plan, accepted, planAfter, stepAfter, attemptsAfter);
    }

    [Theory]
    [InlineData("awaiting-approval", "pending", true, "awaiting-approval", "pending", 0)]
    [InlineData("awaiting-approval", "running", true, "awaiting-approval", "pending", 0)]
    [InlineData("awaiting-approval", "done", true, "awaiting-approval", "pending", 0)]
    [InlineData("awaiting-approval", "failed", true, "awaiting-approval", "pending", 0)]
    [InlineData("awaiting-approval", "parked", true, "awaiting-approval", "pending", 0)]
    [InlineData("approved", "pending", true, "approved", "pending", 0)]
    [InlineData("approved", "running", true, "approved", "pending", 0)]
    [InlineData("approved", "done", true, "approved", "pending", 0)]
    [InlineData("approved", "failed", true, "approved", "pending", 0)]
    [InlineData("approved", "parked", true, "approved", "pending", 0)]
    [InlineData("running", "pending", true, "running", "pending", 0)]
    [InlineData("running", "running", true, "running", "pending", 0)]
    [InlineData("running", "done", true, "running", "pending", 0)]
    [InlineData("running", "failed", true, "running", "pending", 0)]
    [InlineData("running", "parked", true, "running", "pending", 0)]
    [InlineData("blocked", "pending", true, "blocked", "pending", 0)]
    [InlineData("blocked", "running", true, "blocked", "pending", 0)]
    [InlineData("blocked", "done", true, "blocked", "pending", 0)]
    [InlineData("blocked", "failed", true, "blocked", "pending", 0)]
    [InlineData("blocked", "parked", true, "blocked", "pending", 0)]
    [InlineData("done", "pending", true, "done", "pending", 0)]
    [InlineData("done", "running", true, "done", "pending", 0)]
    [InlineData("done", "done", true, "done", "pending", 0)]
    [InlineData("done", "failed", true, "done", "pending", 0)]
    [InlineData("done", "parked", true, "done", "pending", 0)]
    [InlineData("rejected", "pending", true, "rejected", "pending", 0)]
    [InlineData("rejected", "running", true, "rejected", "pending", 0)]
    [InlineData("rejected", "done", true, "rejected", "pending", 0)]
    [InlineData("rejected", "failed", true, "rejected", "pending", 0)]
    [InlineData("rejected", "parked", true, "rejected", "pending", 0)]
    public void Retry_step_automatically_by_plan_and_step_status(string planStatus, string stepStatus, bool accepted, string planAfter, string stepAfter, int attemptsAfter)
    {
        PlanTransition result = PlanTransitions.RetryStepAutomatically(Plan(planStatus, stepStatus), 1);

        AssertOutcome(result.Changed, result.Plan, accepted, planAfter, stepAfter, attemptsAfter);
    }

    [Theory]
    [InlineData("awaiting-approval", "pending", true, "rejected", "pending", 2)]
    [InlineData("awaiting-approval", "running", true, "rejected", "running", 2)]
    [InlineData("awaiting-approval", "done", true, "rejected", "done", 2)]
    [InlineData("awaiting-approval", "failed", true, "rejected", "failed", 2)]
    [InlineData("awaiting-approval", "parked", true, "rejected", "parked", 2)]
    [InlineData("approved", "pending", false, "approved", "pending", 2)]
    [InlineData("approved", "running", false, "approved", "running", 2)]
    [InlineData("approved", "done", false, "approved", "done", 2)]
    [InlineData("approved", "failed", false, "approved", "failed", 2)]
    [InlineData("approved", "parked", false, "approved", "parked", 2)]
    [InlineData("running", "pending", false, "running", "pending", 2)]
    [InlineData("running", "running", false, "running", "running", 2)]
    [InlineData("running", "done", false, "running", "done", 2)]
    [InlineData("running", "failed", false, "running", "failed", 2)]
    [InlineData("running", "parked", false, "running", "parked", 2)]
    [InlineData("blocked", "pending", true, "rejected", "pending", 2)]
    [InlineData("blocked", "running", true, "rejected", "running", 2)]
    [InlineData("blocked", "done", true, "rejected", "done", 2)]
    [InlineData("blocked", "failed", true, "rejected", "failed", 2)]
    [InlineData("blocked", "parked", true, "rejected", "parked", 2)]
    [InlineData("done", "pending", false, "done", "pending", 2)]
    [InlineData("done", "running", false, "done", "running", 2)]
    [InlineData("done", "done", false, "done", "done", 2)]
    [InlineData("done", "failed", false, "done", "failed", 2)]
    [InlineData("done", "parked", false, "done", "parked", 2)]
    [InlineData("rejected", "pending", false, "rejected", "pending", 2)]
    [InlineData("rejected", "running", false, "rejected", "running", 2)]
    [InlineData("rejected", "done", false, "rejected", "done", 2)]
    [InlineData("rejected", "failed", false, "rejected", "failed", 2)]
    [InlineData("rejected", "parked", false, "rejected", "parked", 2)]
    public void Reject_by_plan_and_step_status(string planStatus, string stepStatus, bool accepted, string planAfter, string stepAfter, int attemptsAfter)
    {
        PlanTransition result = PlanTransitions.Reject(Plan(planStatus, stepStatus));

        AssertOutcome(result.Changed, result.Plan, accepted, planAfter, stepAfter, attemptsAfter);
    }

    [Fact]
    public void Approve_resets_only_the_status_and_attempts_of_the_stopped_and_running_steps_of_a_blocked_plan()
    {
        PlanRecord plan = DetailedPlan("blocked", "parked", "running", "failed", "done");
        PlanStep[] before = plan.Steps.ToArray();

        PlanApproval result = PlanTransitions.Approve(plan, Now, retryStopped: true, null, null, null, null);

        Assert.Equal<PlanStep>(
        [
            before[0] with { Status = "pending", Attempts = 0 },
            before[1] with { Attempts = 0 },
            before[2] with { Attempts = 0 },
            before[3]
        ], result.Plan.Steps);
    }

    [Fact]
    public void Skip_step_sets_status_done_replaces_the_note_and_stamps_completion_and_keeps_the_attempts_and_other_fields()
    {
        PlanRecord plan = DetailedPlan("blocked", "parked", "pending");
        PlanStep[] before = plan.Steps.ToArray();

        PlanTransition result = PlanTransitions.SkipStep(plan, 1, Now);

        Assert.Equal<PlanStep>(
        [
            before[0] with { Status = "done", Note = "Skipped by the user: its check was not run.", CompletedUtc = Now },
            before[1]
        ], result.Plan.Steps);
    }

    [Fact]
    public void Retry_step_sets_status_pending_and_attempts_zero_and_keeps_the_note_the_completion_time_and_other_fields()
    {
        PlanRecord plan = DetailedPlan("blocked", "failed", "done");
        PlanStep[] before = plan.Steps.ToArray();

        PlanTransition result = PlanTransitions.RetryStep(plan, 1);

        Assert.Equal<PlanStep>(
        [
            before[0] with { Status = "pending", Attempts = 0 },
            before[1]
        ], result.Plan.Steps);
    }

    [Fact]
    public void Retry_step_automatically_sets_status_pending_and_attempts_zero_and_keeps_the_note_the_completion_time_and_other_fields()
    {
        PlanRecord plan = DetailedPlan("awaiting-approval", "failed", "pending");
        PlanStep[] before = plan.Steps.ToArray();

        PlanTransition result = PlanTransitions.RetryStepAutomatically(plan, 1);

        Assert.Equal<PlanStep>(
        [
            before[0] with { Status = "pending", Attempts = 0 },
            before[1]
        ], result.Plan.Steps);
    }

    [Fact]
    public void Reject_changes_the_plan_status_and_no_step_field()
    {
        PlanRecord plan = DetailedPlan("blocked", "failed", "parked");
        PlanStep[] before = plan.Steps.ToArray();

        PlanTransition result = PlanTransitions.Reject(plan);

        Assert.Equal(PlanStatus.Rejected, result.Plan.Status);
        Assert.Equal<PlanStep>(before, result.Plan.Steps);
        Assert.Equal(plan.ApprovedUtc, result.Plan.ApprovedUtc);
        Assert.Equal(plan.RunDeadlineUtc, result.Plan.RunDeadlineUtc);
    }

    [Theory]
    [InlineData("awaiting-approval", "pending")]
    [InlineData("running", "pending")]
    [InlineData("running", "running")]
    [InlineData("blocked", "done")]
    [InlineData("done", "parked")]
    [InlineData("rejected", "failed")]
    public void Refused_skips_and_retries_leave_the_plan_and_the_run_log_as_they_were(string planStatus, string stepStatus)
    {
        PlanRecord plan = Put(planStatus, stepStatus);
        int eventsBefore = Events(plan).Count;

        PlanRecord? skipped = Store.SkipStep(plan.Id, 1);
        PlanRecord? retried = Store.RetryStep(plan.Id, 1);

        PlanRecord stored = Store.Get(plan.Id)!;
        Assert.Equal((planStatus, stepStatus), (stored.Status, stored.Steps[0].Status));
        Assert.Equal(planStatus, skipped!.Status);
        Assert.Equal(planStatus, retried!.Status);
        Assert.Equal(eventsBefore, Events(stored).Count);
    }

    [Fact]
    public void Reject_writes_no_run_log_event_and_does_not_raise_the_approved_event()
    {
        PlanRecord plan = NewPlan(Step("one"));
        int eventsBefore = Events(plan).Count;
        int raised = 0;
        Action<string> count = _ => raised++;
        Store.Approved += count;

        PlanRecord? rejected = Store.Reject(plan.Id);

        Store.Approved -= count;
        Assert.Equal(PlanStatus.Rejected, rejected!.Status);
        Assert.Equal(eventsBefore, Events(rejected).Count);
        Assert.Equal(0, raised);
    }

    [Fact]
    public async Task A_refused_call_still_saves_the_plan_with_a_new_update_time()
    {
        PlanRecord done = Put(PlanStatus.Done, StepStatus.Done);
        await Task.Delay(20);

        PlanRecord? rejected = Store.Reject(done.Id);

        Assert.Equal(PlanStatus.Done, rejected!.Status);
        Assert.True(rejected.UpdatedUtc > done.UpdatedUtc);
    }

    // The plan with step 1 in the given status and step 2 pending, saved, so the store calls read it back from disk.
    private PlanRecord Put(string planStatus, string stepStatus)
    {
        PlanRecord plan = NewPlan(Step("one"), Step("two"));
        return Store.Update(plan.Id, current => current with
        {
            Status = planStatus,
            Steps = [current.Steps[0] with { Status = stepStatus }, current.Steps[1]]
        })!;
    }

    private static IReadOnlyList<PlanRunEvent> Events(PlanRecord plan) => plan.Events ?? [];
}
