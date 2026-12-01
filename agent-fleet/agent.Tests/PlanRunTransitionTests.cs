using System.Text.RegularExpressions;

namespace AgentFleet.Tests;

// Unit tests of the run transitions: each rule's changed fields, the fields it leaves alone, and its conditions. The rules are
// pure, so the plans are built directly, with no store and no clock.
public sealed class PlanRunTransitionTests
{
    private static readonly DateTimeOffset Earlier = new(2026, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = Earlier.AddMinutes(5);

    private static PlanStep Step(int id, string status, int attempts = 1, string? note = null, DateTimeOffset? started = null) =>
        new(id, "Step " + id, "detail " + id, [], null, "standard", status, note, attempts, started, null);

    private static PlanRecord Plan(string status, params PlanStep[] steps) =>
        new("plan-1", "Title", "Goal", status, null, [], [], [], null, null, steps, Earlier, Earlier, Earlier);

    private static PlanStep StepOf(PlanRecord plan, int stepId) => plan.Steps.Single(step => step.Id == stepId);

    [Fact]
    public void StartCheckedStep_runs_the_plan_and_the_step_and_sets_the_first_start_time()
    {
        PlanRecord plan = Plan(PlanStatus.Approved, Step(1, StepStatus.Pending, attempts: 2, note: "kept"), Step(2, StepStatus.Pending));

        PlanRecord result = PlanRunTransitions.StartCheckedStep(plan, 1, Now);

        Assert.Equal(PlanStatus.Running, result.Status);
        PlanStep step = StepOf(result, 1);
        Assert.Equal(StepStatus.Running, step.Status);
        Assert.Equal(Now, step.StartedUtc);
        Assert.Equal(2, step.Attempts);
        Assert.Equal("kept", step.Note);
        Assert.Equal(StepOf(plan, 2), StepOf(result, 2));
    }

    [Fact]
    public void StartCheckedStep_keeps_the_time_of_an_earlier_start()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Failed, started: Earlier));

        PlanStep step = StepOf(PlanRunTransitions.StartCheckedStep(plan, 1, Now), 1);

        Assert.Equal(StepStatus.Running, step.Status);
        Assert.Equal(Earlier, step.StartedUtc);
    }

    [Fact]
    public void StartStepAttempt_runs_the_step_and_keeps_the_plan_status()
    {
        PlanRecord plan = Plan(PlanStatus.Blocked, Step(1, StepStatus.Pending, attempts: 1));

        PlanRecord result = PlanRunTransitions.StartStepAttempt(plan, 1, 2, Now);

        Assert.Equal(PlanStatus.Blocked, result.Status);
        Assert.Equal(StepStatus.Running, StepOf(result, 1).Status);
        Assert.Equal(Now, StepOf(result, 1).StartedUtc);
    }

    [Fact]
    public void StartStepAttempt_takes_the_larger_of_the_recorded_and_the_new_attempt_count()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Pending, attempts: 3), Step(2, StepStatus.Pending, attempts: 1));

        PlanRecord result = PlanRunTransitions.StartStepAttempt(plan, 1, 2, Now);

        Assert.Equal(3, StepOf(result, 1).Attempts);
        Assert.Equal(1, StepOf(result, 2).Attempts);
        Assert.Equal(StepOf(plan, 2), StepOf(result, 2));
    }

    [Fact]
    public void CompleteStep_marks_the_step_done_with_the_trimmed_note_and_leaves_the_plan_running_while_steps_are_open()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running, note: "old"), Step(2, StepStatus.Pending));

        PlanRecord result = PlanRunTransitions.CompleteStep(plan, 1, "  passed  ", Now);

        Assert.Equal(PlanStatus.Running, result.Status);
        PlanStep step = StepOf(result, 1);
        Assert.Equal(StepStatus.Done, step.Status);
        Assert.Equal("passed", step.Note);
        Assert.Equal(Now, step.CompletedUtc);
        Assert.Equal(StepOf(plan, 2), StepOf(result, 2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CompleteStep_keeps_the_step_note_when_the_given_note_is_blank(string? note)
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running, note: "kept"));

        Assert.Equal("kept", StepOf(PlanRunTransitions.CompleteStep(plan, 1, note, Now), 1).Note);
    }

    [Fact]
    public void CompleteStep_makes_the_plan_done_when_the_step_was_its_last_open_one()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Done), Step(2, StepStatus.Running));

        PlanRecord result = PlanRunTransitions.CompleteStep(plan, 2, null, Now);

        Assert.Equal(PlanStatus.Done, result.Status);
        Assert.Equal(StepStatus.Done, StepOf(result, 2).Status);
    }

    [Fact]
    public void CompleteStep_leaves_a_plan_with_a_failed_step_running()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Failed), Step(2, StepStatus.Running));

        PlanRecord result = PlanRunTransitions.CompleteStep(plan, 2, null, Now);

        Assert.Equal(PlanStatus.Running, result.Status);
    }

    [Fact]
    public void MarkStepSkipped_marks_the_step_done_with_the_skip_note_and_finishes_the_plan_when_it_was_the_last_one()
    {
        PlanRecord plan = Plan(PlanStatus.Blocked, Step(1, StepStatus.Parked, attempts: 2, note: "stuck"));

        PlanRecord result = PlanRunTransitions.MarkStepSkipped(plan, 1, Now);

        Assert.Equal(PlanStatus.Done, result.Status);
        PlanStep step = StepOf(result, 1);
        Assert.Equal(StepStatus.Done, step.Status);
        Assert.Equal("Skipped by the user: its check was not run.", step.Note);
        Assert.Equal(Now, step.CompletedUtc);
        Assert.Equal(2, step.Attempts);
    }

    [Fact]
    public void MarkStepSkipped_leaves_the_plan_blocked_while_other_steps_are_open()
    {
        PlanRecord plan = Plan(PlanStatus.Blocked, Step(1, StepStatus.Failed), Step(2, StepStatus.Pending));

        PlanRecord result = PlanRunTransitions.MarkStepSkipped(plan, 1, Now);

        Assert.Equal(PlanStatus.Blocked, result.Status);
        Assert.Equal(StepOf(plan, 2), StepOf(result, 2));
    }

    [Fact]
    public void FailStepMissingFiles_fails_the_step_with_the_attempt_and_the_missing_files_and_keeps_the_plan_status()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running, attempts: 2, started: Earlier));

        PlanRecord result = PlanRunTransitions.FailStepMissingFiles(plan, 1, "a.txt, b.txt");

        Assert.Equal(PlanStatus.Running, result.Status);
        PlanStep step = StepOf(result, 1);
        Assert.Equal(StepStatus.Failed, step.Status);
        Assert.Equal("Attempt 2 did not create a.txt, b.txt.", step.Note);
        Assert.Equal(Earlier, step.StartedUtc);
    }

    [Fact]
    public void FailStepFailedCheck_fails_the_step_with_the_attempt_and_keeps_the_plan_status()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running, attempts: 3), Step(2, StepStatus.Pending));

        PlanRecord result = PlanRunTransitions.FailStepFailedCheck(plan, 1);

        Assert.Equal(PlanStatus.Running, result.Status);
        PlanStep step = StepOf(result, 1);
        Assert.Equal(StepStatus.Failed, step.Status);
        Assert.Equal("Verification failed on attempt 3.", step.Note);
        Assert.Equal(StepOf(plan, 2), StepOf(result, 2));
    }

    [Fact]
    public void ParkStep_parks_the_step_with_its_note_and_runs_the_plan()
    {
        PlanRecord plan = Plan(PlanStatus.Blocked, Step(1, StepStatus.Running, attempts: 4, started: Earlier), Step(2, StepStatus.Pending));

        PlanRecord result = PlanRunTransitions.ParkStep(plan, 1, "waiting on the tests");

        Assert.Equal(PlanStatus.Running, result.Status);
        PlanStep step = StepOf(result, 1);
        Assert.Equal(StepStatus.Parked, step.Status);
        Assert.Equal("waiting on the tests", step.Note);
        Assert.Equal(4, step.Attempts);
        Assert.Equal(Earlier, step.StartedUtc);
        Assert.Equal(StepOf(plan, 2), StepOf(result, 2));
    }

    [Theory]
    [InlineData(false, PlanStatus.Blocked)]
    [InlineData(true, PlanStatus.Running)]
    public void FailStepAtDeadline_fails_the_step_and_blocks_the_plan_unless_the_block_is_deferred(bool deferPlanBlock, string expectedStatus)
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running, attempts: 2));

        PlanRecord result = PlanRunTransitions.FailStepAtDeadline(plan, 1, "deadline passed", deferPlanBlock);

        Assert.Equal(expectedStatus, result.Status);
        PlanStep step = StepOf(result, 1);
        Assert.Equal(StepStatus.Failed, step.Status);
        Assert.Equal("deadline passed", step.Note);
        Assert.Equal(2, step.Attempts);
    }

    [Fact]
    public void FailStepAndBlockPlan_fails_the_step_and_blocks_the_plan()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running, note: "old"), Step(2, StepStatus.Pending));

        PlanRecord result = PlanRunTransitions.FailStepAndBlockPlan(plan, 1, "cannot replay");

        Assert.Equal(PlanStatus.Blocked, result.Status);
        Assert.Equal(StepStatus.Failed, StepOf(result, 1).Status);
        Assert.Equal("cannot replay", StepOf(result, 1).Note);
        Assert.Equal(StepOf(plan, 2), StepOf(result, 2));
    }

    [Fact]
    public void RequeueStep_puts_the_step_back_to_pending_with_its_attempt_count_and_keeps_the_note()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running, attempts: 5, note: "kept", started: Earlier));

        PlanRecord result = PlanRunTransitions.RequeueStep(plan, 1, 1);

        Assert.Equal(PlanStatus.Running, result.Status);
        PlanStep step = StepOf(result, 1);
        Assert.Equal(StepStatus.Pending, step.Status);
        Assert.Equal(1, step.Attempts);
        Assert.Equal("kept", step.Note);
        Assert.Equal(Earlier, step.StartedUtc);
    }

    [Fact]
    public void RequeueStepWithNote_also_sets_the_note()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running, attempts: 5, note: "old"));

        PlanStep step = StepOf(PlanRunTransitions.RequeueStepWithNote(plan, 1, 2, "recovery failed"), 1);

        Assert.Equal(StepStatus.Pending, step.Status);
        Assert.Equal(2, step.Attempts);
        Assert.Equal("recovery failed", step.Note);
    }

    [Fact]
    public void StopByUser_waits_the_running_steps_again_and_blocks_the_plan()
    {
        PlanRecord plan = Plan(PlanStatus.Running,
            Step(1, StepStatus.Running, note: "old"),
            Step(2, StepStatus.Done),
            Step(3, StepStatus.Failed),
            Step(4, StepStatus.Parked),
            Step(5, StepStatus.Pending));

        PlanRecord result = PlanRunTransitions.StopByUser(plan);

        Assert.Equal(PlanStatus.Blocked, result.Status);
        Assert.Equal(StepStatus.Pending, StepOf(result, 1).Status);
        Assert.Equal("Stopped by the user.", StepOf(result, 1).Note);
        Assert.Equal(StepOf(plan, 2), StepOf(result, 2));
        Assert.Equal(StepOf(plan, 3), StepOf(result, 3));
        Assert.Equal(StepOf(plan, 4), StepOf(result, 4));
        Assert.Equal(StepOf(plan, 5), StepOf(result, 5));
    }

    [Fact]
    public void BlockAfterUnexpectedStop_fails_the_running_steps_and_blocks_the_plan()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running), Step(2, StepStatus.Done), Step(3, StepStatus.Pending));

        PlanRecord result = PlanRunTransitions.BlockAfterUnexpectedStop(plan);

        Assert.Equal(PlanStatus.Blocked, result.Status);
        Assert.Equal(StepStatus.Failed, StepOf(result, 1).Status);
        Assert.Equal("The runner stopped unexpectedly; inspect the run log and worker workspace before retrying.", StepOf(result, 1).Note);
        Assert.Equal(StepOf(plan, 2), StepOf(result, 2));
        Assert.Equal(StepOf(plan, 3), StepOf(result, 3));
    }

    [Fact]
    public void BlockAfterUnexpectedStop_leaves_a_done_plan_as_it_is()
    {
        PlanRecord plan = Plan(PlanStatus.Done, Step(1, StepStatus.Done));

        Assert.Same(plan, PlanRunTransitions.BlockAfterUnexpectedStop(plan));
    }

    [Fact]
    public void BlockPlan_blocks_the_plan_and_leaves_its_steps_alone()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Running));

        PlanRecord result = PlanRunTransitions.BlockPlan(plan);

        Assert.Equal(PlanStatus.Blocked, result.Status);
        Assert.Equal(plan.Steps, result.Steps);
    }

    [Fact]
    public void ResetForResume_waits_the_running_and_failed_steps_again_and_runs_the_plan()
    {
        PlanRecord plan = Plan(PlanStatus.Blocked,
            Step(1, StepStatus.Running, attempts: 2, note: "kept"),
            Step(2, StepStatus.Failed, attempts: 3),
            Step(3, StepStatus.Parked),
            Step(4, StepStatus.Done));

        PlanRecord result = PlanRunTransitions.ResetForResume(plan);

        Assert.Equal(PlanStatus.Running, result.Status);
        Assert.Equal(StepStatus.Pending, StepOf(result, 1).Status);
        Assert.Equal(2, StepOf(result, 1).Attempts);
        Assert.Equal("kept", StepOf(result, 1).Note);
        Assert.Equal(StepStatus.Pending, StepOf(result, 2).Status);
        Assert.Equal(3, StepOf(result, 2).Attempts);
        Assert.Equal(StepOf(plan, 3), StepOf(result, 3));
        Assert.Equal(StepOf(plan, 4), StepOf(result, 4));
    }

    [Fact]
    public void ResetForResume_marks_a_plan_done_when_every_step_already_is()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Done), Step(2, StepStatus.Done));

        PlanRecord result = PlanRunTransitions.ResetForResume(plan);

        Assert.Equal(PlanStatus.Done, result.Status);
        Assert.Equal(plan.Steps, result.Steps);
    }

    [Fact]
    public void BlockIfNothingReady_blocks_an_open_plan_when_no_step_is_ready()
    {
        // The second step waits for the first, which failed, so nothing can run.
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Failed), Step(2, StepStatus.Pending));

        (PlanRecord result, bool nothingReady) = PlanRunTransitions.BlockIfNothingReady(plan);

        Assert.True(nothingReady);
        Assert.Equal(PlanStatus.Blocked, result.Status);
    }

    [Fact]
    public void BlockIfNothingReady_leaves_a_plan_alone_when_a_step_is_ready()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Pending), Step(2, StepStatus.Pending));

        (PlanRecord result, bool nothingReady) = PlanRunTransitions.BlockIfNothingReady(plan);

        Assert.False(nothingReady);
        Assert.Same(plan, result);
    }

    [Fact]
    public void BlockIfNothingReady_leaves_a_finished_plan_alone_but_reports_that_nothing_is_ready()
    {
        PlanRecord plan = Plan(PlanStatus.Running, Step(1, StepStatus.Done), Step(2, StepStatus.Done));

        (PlanRecord result, bool nothingReady) = PlanRunTransitions.BlockIfNothingReady(plan);

        Assert.True(nothingReady);
        Assert.Same(plan, result);
    }

    // Every status written by hand, in any file of the source, must be one of the domain rules' (Planning/Domain). A status
    // assignment elsewhere would bypass the one place that answers how a plan or a step becomes a state.
    [Fact]
    public void Plan_and_step_statuses_are_assigned_only_in_the_planning_domain()
    {
        string? sourceRoot = AppContext.BaseDirectory;
        while (sourceRoot is not null && !File.Exists(Path.Combine(sourceRoot, "agent", "AgentFleet.csproj")))
        {
            sourceRoot = Path.GetDirectoryName(sourceRoot);
        }

        Assert.NotNull(sourceRoot);
        string agentRoot = Path.Combine(sourceRoot, "agent");
        string domainRoot = Path.Combine(agentRoot, "Planning", "Domain") + Path.DirectorySeparatorChar;
        var assignment = new Regex(@"\bStatus\s*=(?![=>])[^;\r\n]*\b(PlanStatus|StepStatus)\.");

        List<string> offenders = [];
        foreach (string file in Directory.EnumerateFiles(agentRoot, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(agentRoot, file);
            if (file.StartsWith(domainRoot, StringComparison.OrdinalIgnoreCase) ||
                relative.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"))
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int index = 0; index < lines.Length; index++)
            {
                if (assignment.IsMatch(lines[index]))
                {
                    offenders.Add($"{relative}:{index + 1}");
                }
            }
        }

        Assert.Empty(offenders);
    }
}
