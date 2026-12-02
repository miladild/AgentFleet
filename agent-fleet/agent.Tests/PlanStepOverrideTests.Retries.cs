using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanStepOverrideTests
{
    [Fact]
    public async Task A_step_with_zero_retries_is_parked_at_once_in_a_plan_that_retries()
    {
        string filePath = Path.Combine(ProjectDirectory, "data.txt");
        File.WriteAllText(filePath, "initial");

        var step = new PlanStepInput("fix", "detail", ["data.txt"], "check", "standard", Retries: 0);
        PlanRecord plan = Store.Create(new PlanDraft("Plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [step], PlanRecoveryScope.WorkerOnly));
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 2)!;

        var agent = new FakeStepAgent((_, _, _) =>
        {
            return Task.FromResult("Working...");
        });

        var notifier = new RecordingNotifier();
        await RepairRunner(agent, _ => Fail("check"), notifier: notifier).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);

        // Should have no StepRetried events with FailureClass "AutoRetry"
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.StepRetried && e.FailureClass == FleetPlanStore.AutoRetryClass);

        // Should have StepParked event with FailureSignature "check-kept-failing"
        PlanRunEvent[] parked = after.Events!.Where(e => e.Kind == RunEventKind.StepParked).ToArray();
        Assert.Single(parked);
        Assert.Equal("check-kept-failing", parked[0].FailureSignature);
    }

    [Fact]
    public async Task A_step_with_its_own_retries_is_retried_in_a_plan_that_does_not()
    {
        string filePath = Path.Combine(ProjectDirectory, "data.txt");
        File.WriteAllText(filePath, "initial");

        var step = new PlanStepInput("fix", "detail", ["data.txt"], "check", "standard", Retries: 1);
        PlanRecord plan = Store.Create(new PlanDraft("Plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [step], PlanRecoveryScope.WorkerOnly));
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;

        int modelCall = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            modelCall++;
            if (modelCall == 3)
            {
                File.WriteAllText(filePath, "fixed");
                return Task.FromResult("Fixed it.");
            }
            return Task.FromResult("Still working...");
        });

        var notifier = new RecordingNotifier();
        await RepairRunner(agent, _ =>
            Path.GetFileName(filePath) == "data.txt" && File.ReadAllText(filePath) == "fixed" ? Pass("check") : Fail("check"),
            roundsPerRung: 1, notifier: notifier).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);

        // Should have exactly one StepRetried event with FailureClass "AutoRetry"
        PlanRunEvent[] retried = after.Events!.Where(e => e.Kind == RunEventKind.StepRetried && e.FailureClass == FleetPlanStore.AutoRetryClass).ToArray();
        Assert.Single(retried);
        Assert.Contains("retry 1 of 1", retried[0].Detail);
    }
}
