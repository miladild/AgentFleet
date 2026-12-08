using System.Text.Json;

namespace AgentFleet.Tests;

// Characterization of the plan transitions as the store applies them: each call, the states it allows and refuses,
// its run-log events and listener calls, and what it returns.
public sealed class PlanTransitionTests : PlanTestBase
{
    private PlanRecord Plan(int steps = 3) =>
        NewPlan(Enumerable.Range(1, steps).Select(i => Step("step " + i)).ToArray());

    // Puts a plan in a given state, the way the runner would leave it: the plan's status, the named steps' statuses,
    // and every step's attempts at 2 so a reset is visible.
    private PlanRecord Put(PlanRecord plan, string status, params (int StepId, string StepStatus)[] steps) =>
        Store.Update(plan.Id, current => current with
        {
            Status = status,
            Steps = current.Steps.Select(step => step with
            {
                Status = steps.FirstOrDefault(s => s.StepId == step.Id) is { StepStatus: { } named } ? named : step.Status,
                Attempts = 2
            }).ToList()
        })!;

    private static IReadOnlyList<PlanRunEvent> Events(PlanRecord? plan) => plan?.Events ?? [];

    private static PlanStep StepOf(PlanRecord plan, int stepId) => plan.Steps.Single(step => step.Id == stepId);

    private static string MissingId => Guid.NewGuid().ToString("N");

    [Fact]
    public void Approve_gives_the_run_time_the_settings_give_at_the_moment_of_approval()
    {
        PlanRecord plan = Plan();
        TimeSpan runTime = TimeSpan.FromHours(3);
        Store.RunDuration = () => runTime;

        PlanRecord approved = Store.Approve(plan.Id)!;

        Assert.Equal(approved.ApprovedUtc!.Value + TimeSpan.FromHours(3), approved.RunDeadlineUtc);
    }

    [Fact]
    public void Approve_starts_an_awaiting_plan_with_the_defaults()
    {
        PlanRecord plan = Plan();

        PlanRecord? approved = Store.Approve(plan.Id);

        Assert.NotNull(approved);
        Assert.Equal(PlanStatus.Approved, approved.Status);
        Assert.NotNull(approved.ApprovedUtc);
        Assert.Equal(approved.ApprovedUtc!.Value + FleetPlanStore.DefaultRunDuration, approved.RunDeadlineUtc);
        Assert.Equal(PlanRecoveryScope.AllowHubRescue, approved.RecoveryScope);
        Assert.Equal(PlanHealChecks.Auto, approved.HealChecks);
        Assert.Equal(PlanAutoRetry.Default, approved.AutoRetries);
        Assert.Equal(PlanSecondOpinion.Off, approved.Review);
        Assert.All(approved.Steps, step => Assert.Equal(StepStatus.Pending, step.Status));
        Assert.DoesNotContain(Events(approved), e => e.Kind == RunEventKind.RetryApproved);
    }

    [Fact]
    public void Approve_normalizes_the_options_it_is_given_and_clamps_the_automatic_retries()
    {
        PlanRecord plan = Plan();

        PlanRecord? approved = Store.Approve(plan.Id, recoveryScope: " WORKER-ONLY ", healChecks: "Ask", autoRetries: 9, review: "AUTO");

        Assert.Equal(PlanRecoveryScope.WorkerOnly, approved!.RecoveryScope);
        Assert.Equal(PlanHealChecks.Ask, approved.HealChecks);
        Assert.Equal(PlanAutoRetry.Max, approved.AutoRetries);
        Assert.Equal(PlanSecondOpinion.Auto, approved.Review);
    }

    [Fact]
    public void Approve_refuses_a_plan_that_is_not_waiting_or_blocked_and_does_not_notify()
    {
        foreach (string status in new[] { PlanStatus.Running, PlanStatus.Approved, PlanStatus.Done, PlanStatus.Rejected })
        {
            PlanRecord plan = Put(Plan(), status);
            int notified = 0;
            Action<string> count = _ => notified++;
            Store.Approved += count;

            PlanRecord? result = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.WorkerOnly);

            Store.Approved -= count;
            Assert.NotNull(result);
            Assert.Equal(status, result.Status);
            Assert.Null(result.ApprovedUtc);
            Assert.Null(result.RecoveryScope);
            Assert.Equal(0, notified);
        }
    }

    [Fact]
    public void Approving_a_blocked_plan_gives_parked_steps_a_fresh_start_and_resets_the_attempts_of_running_and_failed_steps()
    {
        PlanRecord plan = Put(Plan(5), PlanStatus.Blocked,
            (1, StepStatus.Parked), (2, StepStatus.Running), (3, StepStatus.Failed), (4, StepStatus.Done));
        var notified = new List<string>();
        Store.Approved += notified.Add;

        PlanRecord? result = Store.Approve(plan.Id);

        Assert.Equal(PlanStatus.Approved, result!.Status);
        Assert.Equal((StepStatus.Pending, 0), (StepOf(result, 1).Status, StepOf(result, 1).Attempts));
        Assert.Equal((StepStatus.Running, 0), (StepOf(result, 2).Status, StepOf(result, 2).Attempts));
        Assert.Equal((StepStatus.Failed, 0), (StepOf(result, 3).Status, StepOf(result, 3).Attempts));
        Assert.Equal((StepStatus.Done, 2), (StepOf(result, 4).Status, StepOf(result, 4).Attempts));
        Assert.Equal((StepStatus.Pending, 2), (StepOf(result, 5).Status, StepOf(result, 5).Attempts));
        // The returned plan is the one before the run-log event was added; the event is read back from the store.
        PlanRunEvent retry = Events(Store.Get(plan.Id)).Single(e => e.Kind == RunEventKind.RetryApproved);
        Assert.Equal("The user approved another run; a fresh run deadline started.", retry.Detail);
        Assert.Equal([plan.Id], notified);
    }

    [Fact]
    public void Approving_a_blocked_plan_without_retrying_stopped_steps_leaves_parked_steps_parked()
    {
        PlanRecord plan = Put(Plan(2), PlanStatus.Blocked, (1, StepStatus.Parked), (2, StepStatus.Failed));

        PlanRecord? result = Store.Approve(plan.Id, retryStopped: false);

        Assert.Equal(PlanStatus.Approved, result!.Status);
        Assert.Equal((StepStatus.Parked, 2), (StepOf(result, 1).Status, StepOf(result, 1).Attempts));
        Assert.Equal((StepStatus.Failed, 0), (StepOf(result, 2).Status, StepOf(result, 2).Attempts));
        Assert.Contains(Events(Store.Get(plan.Id)), e => e.Kind == RunEventKind.RetryApproved);
    }

    [Fact]
    public void Skipping_a_parked_step_of_a_blocked_plan_marks_it_done_and_keeps_the_plan_blocked_while_steps_remain()
    {
        PlanRecord plan = Put(Plan(3), PlanStatus.Blocked, (2, StepStatus.Parked));

        PlanRecord? result = Store.SkipStep(plan.Id, 2);

        Assert.NotNull(result);
        Assert.Equal(PlanStatus.Blocked, result.Status);
        PlanStep skipped = StepOf(result, 2);
        Assert.Equal(StepStatus.Done, skipped.Status);
        Assert.Equal("Skipped by the user: its check was not run.", skipped.Note);
        Assert.NotNull(skipped.CompletedUtc);
        Assert.Equal(RunEventKind.StepSkipped, Events(result).Last(e => e.StepId == 2).Kind);
    }

    [Fact]
    public void Skipping_the_last_open_step_marks_the_plan_done()
    {
        PlanRecord plan = Put(Plan(2), PlanStatus.Blocked, (1, StepStatus.Done), (2, StepStatus.Failed));

        PlanRecord? result = Store.SkipStep(plan.Id, 2);

        Assert.Equal(PlanStatus.Done, result!.Status);
        Assert.Equal(StepStatus.Done, StepOf(result, 2).Status);
    }

    [Fact]
    public void Skipping_in_a_running_plan_applies_only_to_a_parked_step()
    {
        PlanRecord plan = Put(Plan(2), PlanStatus.Running, (1, StepStatus.Parked), (2, StepStatus.Failed));

        PlanRecord? parked = Store.SkipStep(plan.Id, 1);
        PlanRecord? failed = Store.SkipStep(plan.Id, 2);

        Assert.Equal((PlanStatus.Running, StepStatus.Done), (parked!.Status, StepOf(parked, 1).Status));
        Assert.NotNull(failed);
        Assert.Equal((PlanStatus.Running, StepStatus.Failed), (failed.Status, StepOf(failed, 2).Status));
        Assert.Equal(1, Events(failed).Count(e => e.Kind == RunEventKind.StepSkipped));
    }

    [Fact]
    public void Refused_skips_return_the_plan_unchanged_and_log_nothing()
    {
        PlanRecord awaiting = Plan(2);
        PlanRecord blockedDone = Put(Plan(2), PlanStatus.Blocked, (1, StepStatus.Done));

        PlanRecord? fromAwaiting = Store.SkipStep(awaiting.Id, 1);
        PlanRecord? fromBlocked = Store.SkipStep(blockedDone.Id, 1);

        Assert.Equal((PlanStatus.AwaitingApproval, StepStatus.Pending), (fromAwaiting!.Status, StepOf(fromAwaiting, 1).Status));
        Assert.Equal((PlanStatus.Blocked, StepStatus.Done), (fromBlocked!.Status, StepOf(fromBlocked, 1).Status));
        Assert.DoesNotContain(Events(fromAwaiting), e => e.Kind == RunEventKind.StepSkipped);
        Assert.DoesNotContain(Events(fromBlocked), e => e.Kind == RunEventKind.StepSkipped);
    }

    [Fact]
    public void Skip_returns_null_for_an_unknown_plan_or_step()
    {
        PlanRecord plan = Put(Plan(2), PlanStatus.Blocked, (1, StepStatus.Parked));

        Assert.Null(Store.SkipStep(MissingId, 1));
        Assert.Null(Store.SkipStep(plan.Id, 99));
    }

    [Fact]
    public void Retry_of_a_stopped_step_in_a_blocked_plan_gives_it_a_fresh_start_and_logs_it()
    {
        PlanRecord plan = Put(Plan(4), PlanStatus.Blocked, (1, StepStatus.Failed), (2, StepStatus.Parked), (3, StepStatus.Done), (4, StepStatus.Running));

        PlanRecord? failed = Store.RetryStep(plan.Id, 1);
        PlanRecord? parked = Store.RetryStep(plan.Id, 2);
        PlanRecord? done = Store.RetryStep(plan.Id, 3);
        PlanRecord? running = Store.RetryStep(plan.Id, 4);

        Assert.Equal((StepStatus.Pending, 0), (StepOf(failed!, 1).Status, StepOf(failed!, 1).Attempts));
        Assert.Equal(StepStatus.Pending, StepOf(parked!, 2).Status);
        Assert.Equal(StepStatus.Done, StepOf(done!, 3).Status);
        Assert.Equal(StepStatus.Running, StepOf(running!, 4).Status);
        Assert.Equal("The user asked for this step to be tried again with a fresh repair ladder.",
            Events(parked).Last(e => e.Kind == RunEventKind.StepRetried).Detail);
        Assert.Equal(2, Events(parked).Count(e => e.Kind == RunEventKind.StepRetried));
    }

    [Fact]
    public void Retry_in_a_running_plan_applies_only_to_a_parked_step()
    {
        PlanRecord plan = Put(Plan(2), PlanStatus.Running, (1, StepStatus.Failed), (2, StepStatus.Parked));

        PlanRecord? failed = Store.RetryStep(plan.Id, 1);
        PlanRecord? parked = Store.RetryStep(plan.Id, 2);

        Assert.Equal(StepStatus.Failed, StepOf(failed!, 1).Status);
        Assert.Equal(StepStatus.Pending, StepOf(parked!, 2).Status);
    }

    [Fact]
    public void Retry_in_a_waiting_plan_changes_nothing_and_returns_the_plan()
    {
        PlanRecord plan = Put(Plan(1), PlanStatus.AwaitingApproval, (1, StepStatus.Failed));

        PlanRecord? result = Store.RetryStep(plan.Id, 1);

        Assert.NotNull(result);
        Assert.Equal((PlanStatus.AwaitingApproval, StepStatus.Failed), (result.Status, StepOf(result, 1).Status));
        Assert.DoesNotContain(Events(result), e => e.Kind == RunEventKind.StepRetried);
    }

    [Fact]
    public void Retry_returns_null_for_an_unknown_plan_or_step()
    {
        PlanRecord plan = Put(Plan(1), PlanStatus.Blocked, (1, StepStatus.Failed));

        Assert.Null(Store.RetryStep(MissingId, 1));
        Assert.Null(Store.RetryStep(plan.Id, 99));
    }

    [Fact]
    public void Automatic_retry_resets_a_step_whatever_the_plan_status_and_logs_it_as_the_runner_s_own()
    {
        PlanRecord plan = Put(Plan(1), PlanStatus.AwaitingApproval, (1, StepStatus.Failed));

        PlanRecord? result = Store.RetryStepAutomatically(plan.Id, 1, "Retried by the runner");

        Assert.Equal((StepStatus.Pending, 0), (StepOf(result!, 1).Status, StepOf(result!, 1).Attempts));
        PlanRunEvent logged = Events(result).Last(e => e.Kind == RunEventKind.StepRetried);
        Assert.Equal("Retried by the runner", logged.Detail);
        Assert.Equal("AutoRetry", logged.FailureClass);
    }

    [Fact]
    public void Automatic_retry_returns_null_for_an_unknown_plan_and_the_plan_for_an_unknown_step()
    {
        PlanRecord plan = Put(Plan(1), PlanStatus.Blocked, (1, StepStatus.Parked));

        Assert.Null(Store.RetryStepAutomatically(MissingId, 1, "x"));
        Assert.NotNull(Store.RetryStepAutomatically(plan.Id, 99, "x"));
        Assert.Equal(StepStatus.Parked, StepOf(Store.Get(plan.Id)!, 1).Status);
    }

    [Fact]
    public void Reject_moves_a_waiting_or_blocked_plan_to_rejected_and_refuses_the_others()
    {
        PlanRecord waiting = Plan(1);
        PlanRecord blocked = Put(Plan(1), PlanStatus.Blocked);
        PlanRecord running = Put(Plan(1), PlanStatus.Running);
        PlanRecord done = Put(Plan(1), PlanStatus.Done);

        Assert.Equal(PlanStatus.Rejected, Store.Reject(waiting.Id)!.Status);
        Assert.Equal(PlanStatus.Rejected, Store.Reject(blocked.Id)!.Status);
        Assert.Equal(PlanStatus.Running, Store.Reject(running.Id)!.Status);
        Assert.Equal(PlanStatus.Done, Store.Reject(done.Id)!.Status);
        Assert.Null(Store.Reject(MissingId));
    }

    [Fact]
    public void The_saved_plan_and_its_steps_keep_exactly_the_same_property_names()
    {
        Plan(1);

        string json = File.ReadAllText(Directory.GetFiles(PlansDirectory, "*.json").Single());
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement step = document.RootElement.GetProperty("steps")[0];

        string[] planNames = document.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        string[] stepNames = step.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[]
        {
            "approvedUtc", "assumptions", "autoRetries", "contextId", "createdUtc", "diagram", "diagramNote", "events",
            "evidence", "exportedPlanPath", "frozenTests", "goal", "healChecks", "id", "openQuestions", "recoveryScope",
            "requirements", "review", "risks", "runDeadlineUtc", "status", "steps", "title", "updatedUtc", "workingDirectory"
        }, planNames);
        Assert.Equal(new[]
        {
            "attempts", "autoRetries", "completedUtc", "dependsOn", "detail", "evidence", "files", "id", "machine",
            "note", "originalVerify", "parallelGroup", "rescue", "retrySafe", "review", "startedUtc", "status", "tier",
            "title", "verify"
        }, stepNames);
    }

    // The pure rules, called directly: no store, no lock, the time passed in.
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    // A plan of one step per status given, in order, with ids 1..n.
    private PlanRecord Shaped(string status, params string[] stepStatuses)
    {
        PlanRecord plan = Plan(stepStatuses.Length);
        return plan with { Status = status, Steps = plan.Steps.Select((step, i) => step with { Status = stepStatuses[i] }).ToList() };
    }

    [Fact]
    public void Pure_approve_restarts_parked_steps_only_when_asked_and_uses_the_time_it_is_given()
    {
        PlanRecord blocked = Shaped(PlanStatus.Blocked, StepStatus.Parked, StepStatus.Failed);

        PlanApproval retried = PlanTransitions.Approve(blocked, Now, true, null, null, null, null);
        PlanApproval kept = PlanTransitions.Approve(blocked, Now, false, null, null, null, null);

        Assert.True(retried.Changed);
        Assert.True(retried.RetryingBlockedPlan);
        Assert.Equal(Now, retried.Plan.ApprovedUtc);
        Assert.Equal(Now + FleetPlanStore.DefaultRunDuration, retried.Plan.RunDeadlineUtc);
        Assert.Equal(StepStatus.Pending, retried.Plan.Steps[0].Status);
        Assert.Equal(StepStatus.Parked, kept.Plan.Steps[0].Status);
    }

    [Fact]
    public void Pure_approve_of_a_waiting_plan_is_not_a_retry_and_a_running_plan_is_refused()
    {
        PlanApproval waiting = PlanTransitions.Approve(Shaped(PlanStatus.AwaitingApproval, StepStatus.Pending), Now, true, null, null, null, null);
        PlanRecord running = Shaped(PlanStatus.Running, StepStatus.Running);
        PlanApproval refused = PlanTransitions.Approve(running, Now, true, null, null, null, null);

        Assert.True(waiting.Changed);
        Assert.False(waiting.RetryingBlockedPlan);
        Assert.Equal(PlanStatus.Approved, waiting.Plan.Status);
        Assert.False(refused.Changed);
        Assert.Same(running, refused.Plan);
    }

    [Fact]
    public void Pure_skip_of_the_last_open_step_marks_the_plan_done_and_a_done_step_is_refused()
    {
        PlanRecord plan = Shaped(PlanStatus.Blocked, StepStatus.Done, StepStatus.Parked);

        PlanTransition skipped = PlanTransitions.SkipStep(plan, 2, Now);
        PlanTransition refused = PlanTransitions.SkipStep(plan, 1, Now);

        Assert.True(skipped.Changed);
        Assert.Equal(PlanStatus.Done, skipped.Plan.Status);
        Assert.Equal(Now, skipped.Plan.Steps[1].CompletedUtc);
        Assert.False(refused.Changed);
        Assert.Same(plan, refused.Plan);
    }

    [Fact]
    public void Pure_retry_rules_follow_the_plan_status_and_the_automatic_retry_needs_only_the_step()
    {
        PlanRecord blocked = Shaped(PlanStatus.Blocked, StepStatus.Failed, StepStatus.Running);
        PlanRecord waiting = Shaped(PlanStatus.AwaitingApproval, StepStatus.Failed);

        Assert.True(PlanTransitions.RetryStep(blocked, 1).Changed);
        Assert.False(PlanTransitions.RetryStep(blocked, 2).Changed);
        Assert.False(PlanTransitions.RetryStep(blocked, 9).Changed);
        Assert.False(PlanTransitions.RetryStep(waiting, 1).Changed);
        Assert.True(PlanTransitions.RetryStepAutomatically(waiting, 1).Changed);
        Assert.Equal(StepStatus.Pending, PlanTransitions.RetryStepAutomatically(waiting, 1).Plan.Steps[0].Status);
        Assert.False(PlanTransitions.RetryStepAutomatically(waiting, 9).Changed);
    }

    [Fact]
    public void Pure_reject_is_refused_for_a_running_or_done_plan()
    {
        PlanTransition rejected = PlanTransitions.Reject(Shaped(PlanStatus.Blocked, StepStatus.Running));
        PlanTransition running = PlanTransitions.Reject(Shaped(PlanStatus.Running, StepStatus.Running));
        PlanTransition done = PlanTransitions.Reject(Shaped(PlanStatus.Done, StepStatus.Done));

        Assert.True(rejected.Changed);
        Assert.Equal(PlanStatus.Rejected, rejected.Plan.Status);
        Assert.False(running.Changed);
        Assert.Equal(PlanStatus.Running, running.Plan.Status);
        Assert.False(done.Changed);
        Assert.Equal(PlanStatus.Done, done.Plan.Status);
    }

    [Fact]
    public void Step_lookup_and_WithStep_touch_only_the_named_step_and_the_step_flags_follow_the_status()
    {
        PlanRecord plan = Shaped(PlanStatus.Running, StepStatus.Done, StepStatus.Parked, StepStatus.Failed, StepStatus.Pending);

        PlanRecord changed = plan.WithStep(2, s => s with { Note = "changed" });

        Assert.Null(plan.Step(7));
        Assert.Same(plan.Steps[0], changed.Steps[0]);
        Assert.Equal("changed", changed.Step(2)!.Note);
        Assert.Equal([true, false, false, false], plan.Steps.Select(s => s.IsDone));
        Assert.Equal([false, true, true, false], plan.Steps.Select(s => s.IsStopped));
    }
}
