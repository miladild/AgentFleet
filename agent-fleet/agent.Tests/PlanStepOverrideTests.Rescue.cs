using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanStepOverrideTests
{
    [Fact]
    public async Task A_step_set_to_worker_only_never_calls_the_hub_in_a_plan_that_allows_it()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        string filePath = Path.Combine(ProjectDirectory, "test.txt");
        File.WriteAllText(filePath, "initial");

        var step = new PlanStepInput("work", "detail", ["test.txt"], "check", "standard", Rescue: "worker-only");
        PlanRecord plan = Store.Create(new PlanDraft("Plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [step], PlanRecoveryScope.AllowHubRescue));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out _)!;
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.AllowHubRescue, autoRetries: 0)!;

        var agent = new FakeStepAgent((_, _, _) =>
        {
            return Task.FromResult("Tried but not editing.");
        }, toolCalls: 2, editToolCalled: false);

        await RepairRunner(agent, _ => Fail("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;

        // No call should have Machine "hub"
        Assert.DoesNotContain(agent.Calls, c => c.Machine == "hub");

        // Should have no RungChanged event (step never went to hub rung 2)
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.RungChanged && e.Rung == 2);
    }

    [Fact]
    public async Task A_step_set_to_allow_hub_rescue_calls_the_hub_in_a_worker_only_plan()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        string filePath = Path.Combine(ProjectDirectory, "test.txt");
        File.WriteAllText(filePath, "initial");

        var step = new PlanStepInput("work", "detail", ["test.txt"], "check", "standard", Rescue: "allow-hub-rescue");
        PlanRecord plan = Store.Create(new PlanDraft("Plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [step], PlanRecoveryScope.WorkerOnly));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out _)!;
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;

        int callCount = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            callCount++;
            if (callCount >= 3)  // After worker fails on rung 1, hub is called on rung 2
            {
                File.WriteAllText(filePath, "fixed");
                return Task.FromResult("Fixed by hub.");
            }
            return Task.FromResult("Trying...");
        });

        await RepairRunner(agent, _ =>
            Path.GetFileName(filePath) == "test.txt" && File.ReadAllText(filePath) == "fixed" ? Pass("check") : Fail("check"),
            options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);

        // Should have at least one call to the hub
        Assert.Contains(agent.Calls, c => c.Machine == "hub");
    }
}
