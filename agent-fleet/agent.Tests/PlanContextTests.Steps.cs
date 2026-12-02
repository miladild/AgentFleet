using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanContextTests : ContextTestBase
{
    [Fact]
    public async Task A_skipped_step_counts_as_done_and_the_plan_goes_on_with_the_next_one()
    {
        PlanRecord plan = Approved(Plans, Step("Write a", "a.txt"), Step("Write b", "b.txt"));
        Plans.Update(plan.Id, current => current with { Status = PlanStatus.Blocked });

        Assert.Equal(PlanStatus.Blocked, Plans.SkipStep(plan.Id, 1)!.Status);
        PlanRecord resumed = Plans.Approve(plan.Id, autoRetries: 0)!;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(_project, "b.txt"), "b");
            return Task.FromResult("Wrote b.");
        });
        await Runner(agent).RunPlanAsync(resumed.Id, default);

        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Contains("(2 of 2)", Assert.Single(agent.Calls).Prompt);
        Assert.StartsWith("Skipped by the user", after.Steps[0].Note);
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepSkipped && e.StepId == 1);
    }

    [Fact]
    public async Task A_step_retried_after_its_plan_blocked_is_told_what_went_wrong_and_starts_its_attempts_again()
    {
        // Measured: after "retry" on a blocked plan, the step's first attempt had nothing of the failure in its prompt,
        // and its attempt count went on from three ("4 of 3").
        PlanRecord plan = Approved(Plans, Step("Write the slug helper", "a.txt"));
        bool fixedNow = false;
        var tools = new PlanTools(Plans, Valid, (command, _, _) => Task.FromResult(
            command.StartsWith("git ", StringComparison.Ordinal) || fixedNow
                ? "Exit code: 0\n--- stdout ---\nok"
                : "Exit code: 1\n--- stdout ---\nnot ok 1 - slug keeps accents"), Journal);
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(File1, "slug");
            return Task.FromResult("Done.");
        });
        PlanRunner Runner() => RecordingRunner(agent, tools);

        await Runner().RunPlanAsync(plan.Id, default);
        Assert.Equal(PlanStatus.Blocked, Plans.Get(plan.Id)!.Status);
        // Two conversations: the first one's second round changed no file and brought the same failure back, so the second one
        // (a fresh start with a brief) got the step; on the last rung a round that changes nothing is spent like any other, so it
        // had its three rounds, and each brought the same failure back with no file changed.
        Assert.Equal(2, Plans.Get(plan.Id)!.Steps[0].Attempts);
        Assert.Equal(5, agent.Calls.Count);

        fixedNow = true;
        Plans.Approve(plan.Id, autoRetries: 0);
        await Runner().RunPlanAsync(plan.Id, default);

        string resumed = agent.Calls[5].Prompt;
        Assert.Contains("tried before and did not pass", resumed);
        Assert.Contains("slug keeps accents", resumed);
        PlanRecord after = Plans.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.RetryApproved);
    }

    [Fact]
    public async Task A_skipped_step_hands_over_to_the_next_one_and_says_its_check_never_ran()
    {
        PlanRecord plan = Approved(Plans, Step("Write a", "a.txt"), Step("Write b", "b.txt"));
        Plans.Update(plan.Id, current => current with { Status = PlanStatus.Blocked });
        PlanRunner runner = Runner(new FakeStepAgent((_, _, _) => Task.FromResult("ok")));

        runner.SkipStep(plan.Id, 1);

        string contextId = Plans.Get(plan.Id)!.ContextId!;
        HandoffEnvelope handoff = Store.LatestHandoff(contextId, FleetPlanContext.StepTaskId(plan.Id, 2))!.Envelope;
        Assert.Equal(FleetPlanContext.StepTaskId(plan.Id, 2), handoff.TaskId);
        Assert.StartsWith("Do step 2", handoff.NextAction);
        Assert.Contains("skipped by the user and its check was NOT run", Assert.Single(handoff.VerificationEvidence));
        Assert.Contains(handoff.CompletedWork, line => line.Contains("Skipped by the user"));
    }

    [Fact]
    public void Only_a_stopped_or_blocked_plan_can_skip_a_step()
    {
        PlanRecord plan = Approved(Plans, Step("Write a", "a.txt"));

        Assert.Equal(StepStatus.Pending, Plans.SkipStep(plan.Id, 1)!.Steps[0].Status);
        Assert.Null(Plans.SkipStep(plan.Id, 9));
    }
}
