using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanStepOverrideTests
{
    [Fact]
    public async Task A_step_with_review_off_is_not_reviewed_in_a_plan_that_reviews()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        string filePath = Path.Combine(ProjectDirectory, "test.txt");
        File.WriteAllText(filePath, "initial");

        var step = new PlanStepInput("work", "detail", ["test.txt"], "check", "standard", Review: "off");
        PlanRecord plan = Store.Create(new PlanDraft("Plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [step], PlanRecoveryScope.AllowHubRescue));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out _)!;
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.AllowHubRescue, autoRetries: 0, review: PlanSecondOpinion.Auto)!;

        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(filePath, "done");
            return Task.FromResult("Done.");
        })
        {
            Auditor = _ => new StepAgentReply("PASS\nLooks good.", 0, false)
        };

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);

        // No audit calls for step review
        Assert.DoesNotContain(agent.Audits, a => a.Role == PlanRunnerToolPolicy.StepReviewRole);
    }

    [Fact]
    public async Task A_step_with_review_auto_is_reviewed_in_a_plan_that_does_not()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        string filePath = Path.Combine(ProjectDirectory, "test.txt");
        File.WriteAllText(filePath, "initial");

        var step = new PlanStepInput("work", "detail", ["test.txt"], "check", "standard", Review: "auto");
        PlanRecord plan = Store.Create(new PlanDraft("Plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [step], PlanRecoveryScope.AllowHubRescue));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out _)!;
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.AllowHubRescue, autoRetries: 0, review: PlanSecondOpinion.Off)!;

        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(filePath, "done");
            return Task.FromResult("Done.");
        })
        {
            Auditor = _ => new StepAgentReply("PASS\nLooks good.", 0, false)
        };

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);

        // Should have exactly one audit call for step review
        FakeAuditCall[] audits = agent.Audits.Where(a => a.Role == PlanRunnerToolPolicy.StepReviewRole).ToArray();
        Assert.Single(audits);
        Assert.Equal("step-review", audits[0].Role);
    }
}
