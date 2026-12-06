namespace AgentFleet.Tests;

/// <summary>
/// The baseline of the whole-project check ("this step broke a check that was green"), the removed-file lists and the hung-check
/// marks are kept per step and per plan: a step's outcome counts only once the step is accepted, only for the steps that depend
/// on it, and nothing outlives a retry of the step or the end of the plan.
/// </summary>
public sealed class FinalCheckBaselineTests
{
    private static PlanStep Step(int id, string? group = null, int[]? dependsOn = null) =>
        new(id, $"step {id}", "detail", [], "check", "standard", StepStatus.Pending, null, 0, null, null, ParallelGroup: group, DependsOn: dependsOn);

    private static PlanRecord Plan(params PlanStep[] steps)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return new PlanRecord("plan-1", "plan", "goal", PlanStatus.Running, null, [], [], [], null, null, steps, now, now, now);
    }

    private static void Accepted(FinalCheckOutcomes outcomes, int stepId, bool passed)
    {
        outcomes.NoteRun("plan-1", stepId, passed);
        outcomes.Accept("plan-1", stepId);
    }

    [Fact]
    public void An_outcome_that_was_not_accepted_is_no_baseline()
    {
        PlanRecord plan = Plan(Step(1), Step(2), Step(3));
        var outcomes = new FinalCheckOutcomes();
        outcomes.NoteRun("plan-1", 1, true);

        Assert.Null(outcomes.BaselineFor(plan, plan.Steps[1]));
    }

    [Fact]
    public void A_step_in_a_parallel_group_does_not_take_a_sibling_as_its_baseline()
    {
        // Step 1 left the check red; step 2, a sibling, fixed it in its own workspace and was accepted; step 3 started from step 1.
        PlanRecord plan = Plan(Step(1), Step(2, "g"), Step(3, "g"), Step(4));
        var outcomes = new FinalCheckOutcomes();
        Accepted(outcomes, 1, false);
        Accepted(outcomes, 2, true);

        Assert.False(outcomes.BaselineFor(plan, plan.Steps[2]));
        Assert.True(outcomes.BaselineFor(plan, plan.Steps[3]) is not null);
    }

    [Fact]
    public void The_baseline_is_the_latest_accepted_outcome_among_the_steps_that_are_depended_on()
    {
        PlanRecord plan = Plan(Step(1), Step(2, dependsOn: [1]), Step(3, dependsOn: [1, 2]), Step(4, dependsOn: [1]));
        var outcomes = new FinalCheckOutcomes();
        Accepted(outcomes, 2, false);
        Accepted(outcomes, 1, true);

        Assert.True(outcomes.BaselineFor(plan, plan.Steps[2]));
        Assert.True(outcomes.BaselineFor(plan, plan.Steps[3]));
    }

    [Fact]
    public void Without_recorded_dependencies_the_baseline_is_the_previous_accepted_step_in_sequence()
    {
        PlanRecord plan = Plan(Step(1), Step(2), Step(3));
        var outcomes = new FinalCheckOutcomes();
        Accepted(outcomes, 1, true);
        Accepted(outcomes, 2, false);

        Assert.False(outcomes.BaselineFor(plan, plan.Steps[2]));
    }

    [Fact]
    public void A_baseline_that_is_unknown_stays_unknown()
    {
        PlanRecord plan = Plan(Step(1), Step(2));

        Assert.Null(new FinalCheckOutcomes().BaselineFor(plan, plan.Steps[1]));
    }

    [Fact]
    public void A_step_that_starts_again_drops_its_own_outcome()
    {
        PlanRecord plan = Plan(Step(1), Step(2));
        var outcomes = new FinalCheckOutcomes();
        Accepted(outcomes, 1, true);
        outcomes.NoteRun("plan-1", 1, true);

        outcomes.ForgetStep("plan-1", 1);
        outcomes.Accept("plan-1", 1);

        Assert.Null(outcomes.BaselineFor(plan, plan.Steps[1]));
    }

    [Fact]
    public void The_outcomes_of_a_plan_are_dropped_when_it_ends_and_those_of_another_plan_are_kept()
    {
        var outcomes = new FinalCheckOutcomes();
        Accepted(outcomes, 1, true);
        outcomes.NoteRun("plan-2", 1, true);
        outcomes.Accept("plan-2", 1);
        PlanRecord other = Plan(Step(1), Step(2)) with { Id = "plan-2" };

        outcomes.ForgetPlan("plan-1");

        Assert.Null(outcomes.BaselineFor(Plan(Step(1), Step(2)), Plan(Step(1), Step(2)).Steps[1]));
        Assert.True(outcomes.BaselineFor(other, other.Steps[1]));
    }

    [Fact]
    public void A_hung_check_is_unmarked_when_its_step_starts_again_and_when_its_plan_ends()
    {
        PlanRecord plan = Plan(Step(1), Step(2));
        var hung = new HungChecks();

        Assert.True(hung.Mark(plan, plan.Steps[0]));
        Assert.False(hung.Mark(plan, plan.Steps[0]));
        Assert.True(hung.Mark(plan, plan.Steps[1]));

        hung.ForgetStep(plan.Id, 1);
        Assert.False(hung.Has(plan, plan.Steps[0]));
        Assert.True(hung.Has(plan, plan.Steps[1]));
        Assert.True(hung.Mark(plan, plan.Steps[0]));

        hung.ForgetPlan(plan.Id);
        Assert.False(hung.Has(plan, plan.Steps[0]));
        Assert.False(hung.Has(plan, plan.Steps[1]));
    }

    [Fact]
    public void A_file_removed_in_every_round_is_listed_once_and_a_step_that_starts_again_starts_empty()
    {
        var removed = new RemovedLeftovers();

        removed.Add("plan-1", 1, ["test/alerts-1.json", "debug.json"]);
        removed.Add("plan-1", 1, ["test/alerts-1.json"]);
        removed.Add("plan-1", 2, ["other.json"]);

        Assert.Equal(["test/alerts-1.json", "debug.json"], removed.Of("plan-1", 1));

        removed.ForgetStep("plan-1", 1);
        Assert.Empty(removed.Of("plan-1", 1));
        Assert.Equal(["other.json"], removed.Of("plan-1", 2));

        removed.ForgetPlan("plan-1");
        Assert.Empty(removed.Of("plan-1", 2));
    }
}
