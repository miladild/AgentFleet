using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

/// <summary>
/// A step that broke the whole-project check, which was green after the step before it, is not accepted while the check still
/// fails after its extra rounds: it is sent back and counts as a failed round on the repair ladder. A failure that was there before
/// the step started keeps its single extra round and is then accepted.
/// </summary>
public sealed partial class PlanNoChangeTestsFinalCheck : PlanNoChangeTestBase
{
    private const string SentBackKind = "final-check-sent-back";

    private int EventsOfKind(string planId, string kind) => Store.Get(planId)?.Events?.Count(runEvent => runEvent.Kind == kind) ?? 0;

    [Fact]
    public async Task A_step_that_broke_a_green_whole_project_check_is_not_accepted_when_it_still_fails_after_its_extra_rounds()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["c.txt"]);
        var commands = new List<string>();
        FakeStepAgent agent = ThreeStepAgent(breakText: "broken", repairText: "still broken");

        await RepairRunner(agent, ThreeStepVerify(commands, BrokenOldTest)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.NotEqual(StepStatus.Done, after.Steps[1].Status);
        Assert.NotEqual(PlanStatus.Done, after.Status);
        Assert.True(EventsOfKind(plan.Id, SentBackKind) >= 1);
        Assert.True(FinalCheckRounds(plan.Id) >= 2);
        PlanRunEvent sentBack = after.Events!.First(runEvent => runEvent.Kind == SentBackKind);
        Assert.Contains("still fails on the whole project", sentBack.Detail, StringComparison.Ordinal);
        Assert.Contains(agent.Sessions.SelectMany(session => session.Messages),
            message => message.Text.Contains("This step is not accepted until the whole-project check is green again", StringComparison.Ordinal) &&
                       message.Text.Contains("rejects zero", StringComparison.Ordinal) &&
                       message.Text.Contains("test/old.test.ts", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_step_that_broke_a_green_check_gets_two_extra_rounds_and_is_accepted_when_the_second_fixes_it()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        PlanRecord plan = ThreeStepPlan(["c.txt"]);
        var commands = new List<string>();
        int repairs = 0;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("project's final check", StringComparison.Ordinal))
            {
                WriteProjectFile("b.txt", ++repairs >= 2 ? "fixed" : "still broken");
            }
            else if (prompt.Contains("This step (1 of 3)", StringComparison.Ordinal))
            {
                WriteProjectFile("a.txt", "new a");
            }
            else if (prompt.Contains("This step (2 of 3)", StringComparison.Ordinal))
            {
                WriteProjectFile("b.txt", "broken");
            }
            else
            {
                WriteProjectFile("c.txt", "new c");
                WriteProjectFile("b.txt", "fixed");
            }

            return Task.FromResult("Done.");
        });

        await RepairRunner(agent, ThreeStepVerify(commands, BrokenOldTest)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, FinalCheckRounds(plan.Id));
        Assert.Equal(0, EventsOfKind(plan.Id, SentBackKind));
    }

    [Fact]
    public async Task A_failure_that_was_already_there_before_the_step_keeps_its_single_extra_round_and_is_accepted()
    {
        SeedFiles("a.txt", "b.txt", "c.txt");
        // The whole-project check is red from the start: step 1 leaves b.txt broken, so no green baseline exists for step 2.
        PlanRecord plan = ThreeStepPlan(["c.txt"]);
        var commands = new List<string>();
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("project's final check", StringComparison.Ordinal))
            {
                WriteProjectFile("b.txt", "still broken");
            }
            else if (prompt.Contains("This step (1 of 3)", StringComparison.Ordinal))
            {
                WriteProjectFile("a.txt", "new a");
                WriteProjectFile("b.txt", "broken");
            }
            else if (prompt.Contains("This step (2 of 3)", StringComparison.Ordinal))
            {
                WriteProjectFile("b.txt", "broken too");
            }
            else
            {
                WriteProjectFile("c.txt", "new c");
                WriteProjectFile("b.txt", "fixed");
            }

            return Task.FromResult("Done.");
        });

        await RepairRunner(agent, ThreeStepVerify(commands, BrokenOldTest)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(StepStatus.Done, after.Steps[1].Status);
        Assert.Equal(0, EventsOfKind(plan.Id, SentBackKind));
        Assert.Equal(2, FinalCheckRounds(plan.Id));
    }
}
