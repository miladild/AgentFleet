using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanSecondOpinionTests : PlanTestBase
{
    [Fact]
    public async Task Conservative_mode_uses_another_worker_for_the_second_opinion_and_says_why()
    {
        FleetOptions options = OptionsWithNodes(HubNode(), WorkerNode("worker-a"), WorkerNode("worker-b"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        FleetModeService mode = ModeService(FleetMode.Conservative);
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);
        var agent = ReviewedAgent("implementation", _ => new StepAgentReply("PASS\nThe rule and its test agree.", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health, modeService: mode).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        FakeAuditCall review = Assert.Single(agent.Audits, a => a.Role == PlanRunnerToolPolicy.StepReviewRole);
        Assert.Equal("worker-b", review.Machine);
        Assert.Contains(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.StepReview && e.FailureClass == "Passed" &&
            e.Detail.Contains("Hub mode is Conservative, so the hub only gets one last try", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Aggressive_mode_uses_the_hub_for_the_second_opinion()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        FleetModeService mode = ModeService(FleetMode.Aggressive);
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);
        var agent = ReviewedAgent("implementation", _ => new StepAgentReply("PASS\nThe rule and its test agree.", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health, modeService: mode).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        FakeAuditCall review = Assert.Single(agent.Audits, a => a.Role == PlanRunnerToolPolicy.StepReviewRole);
        Assert.Equal("hub", review.Machine);
        Assert.Equal("heavy", review.Tier);
    }

    [Fact]
    public async Task A_worker_only_plan_is_reviewed_by_another_worker_never_by_the_hub()
    {
        FleetOptions options = OptionsWithNodes(HubNode(), WorkerNode("worker-a"), WorkerNode("worker-b", "light"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());

        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.WorkerOnly);
        ApproveForReview(plan, PlanRecoveryScope.WorkerOnly);

        var agent = ReviewedAgent("version 1", _ => new StepAgentReply("PASS", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);

        // The reviewer is worker-b, not the hub
        FakeAuditCall? audit = agent.Audits.FirstOrDefault(a => a.Role == PlanRunnerToolPolicy.StepReviewRole);
        Assert.NotNull(audit);
        Assert.Equal("worker-b", audit.Machine);
        Assert.NotEqual("hub", audit.Machine);
    }

    [Fact]
    public async Task A_second_opinion_is_not_asked_of_a_worker_that_is_not_ready_and_goes_to_the_next_ready_one()
    {
        FleetOptions options = OptionsWithNodes(HubNode(), WorkerNode("worker-a"), WorkerNode("worker-b"), WorkerNode("worker-c"));
        var health = new FleetHealthMonitor(options, SomeNodesDown("worker-b.example.test"));
        await health.GetAllAsync();

        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.WorkerOnly);
        ApproveForReview(plan, PlanRecoveryScope.WorkerOnly);

        var agent = ReviewedAgent("version 1", _ => new StepAgentReply("PASS\nLooks good.", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        FakeAuditCall review = Assert.Single(agent.Audits, a => a.Role == PlanRunnerToolPolicy.StepReviewRole);
        Assert.Equal("worker-c", review.Machine);
    }

    [Fact]
    public async Task Aggressive_mode_does_not_ask_a_hub_that_is_not_ready_and_uses_the_next_ready_worker()
    {
        FleetOptions options = OptionsWithNodes(HubNode(), WorkerNode("worker-a"), WorkerNode("worker-b"));
        var health = new FleetHealthMonitor(options, SomeNodesDown("hub.example.test"));
        await health.GetAllAsync();
        FleetModeService mode = ModeService(FleetMode.Aggressive);

        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);

        var agent = ReviewedAgent("version 1", _ => new StepAgentReply("PASS\nLooks good.", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health, modeService: mode).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        FakeAuditCall review = Assert.Single(agent.Audits, a => a.Role == PlanRunnerToolPolicy.StepReviewRole);
        Assert.Equal("worker-b", review.Machine);
        Assert.Equal("standard", review.Tier);
    }

    [Fact]
    public async Task Without_a_health_monitor_the_second_opinion_keeps_the_existing_choice()
    {
        FleetOptions options = OptionsWithNodes(HubNode(), WorkerNode("worker-a"), WorkerNode("worker-b"));

        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.WorkerOnly);
        ApproveForReview(plan, PlanRecoveryScope.WorkerOnly);

        var agent = ReviewedAgent("version 1", _ => new StepAgentReply("PASS\nLooks good.", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health: null).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        FakeAuditCall review = Assert.Single(agent.Audits, a => a.Role == PlanRunnerToolPolicy.StepReviewRole);
        Assert.Equal("worker-b", review.Machine);
    }
}
