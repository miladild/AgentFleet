using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanSecondOpinionTests : PlanTestBase
{
    [Fact]
    public async Task Approval_without_a_review_choice_defaults_off_and_does_not_ask_a_reviewer()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        PlanRecord approved = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.AllowHubRescue, autoRetries: 0)!;
        Assert.Equal(PlanSecondOpinion.Off, approved.Review);

        var agent = WritingAgent("version 1");

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Empty(agent.Audits);
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.StepReview);
    }

    [Fact]
    public async Task A_two_step_plan_without_review_labels_each_check_and_reports_zero_reviews()
    {
        string project = ProjectDirectory;
        File.WriteAllText(Path.Combine(project, "first.txt"), "initial");
        File.WriteAllText(Path.Combine(project, "second.txt"), "initial");
        PlanStepInput[] steps =
        [
            new("first", "Write the first file", ["first.txt"], "check", "standard"),
            new("second", "Write the second file", ["second.txt"], "check", "standard")
        ];
        PlanRecord plan = Store.Create(new PlanDraft("Plan", "goal", project, ["a"], ["q?"], ["r"], null, null,
            steps, PlanRecoveryScope.WorkerOnly));
        Store.SelectMachine(plan.Id, 1, "worker-a", out _);
        Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0);

        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(project, "first.txt"), "updated");
            File.WriteAllText(Path.Combine(project, "second.txt"), "updated");
            return Task.FromResult("Done.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        PlanRunEvent[] stepDone = Store.Get(plan.Id)!.Events!
            .Where(e => e.Kind == RunEventKind.StepDone).ToArray();
        Assert.Equal(2, stepDone.Length);
        Assert.All(stepDone, e => Assert.Contains("Evidence: own check only; no independent review.", e.Detail));
        PlanRecord finished = Store.Get(plan.Id)!;
        Assert.All(finished.Steps, step => Assert.Equal(PlanEvidence.OwnCheckOnly, step.Evidence));
        Assert.Equal(PlanEvidence.OwnCheckOnly, finished.Evidence);
        Assert.Equal(PlanEvidence.OwnCheckOnly, Assert.Single(Store.List()).Evidence);
        PlanRunEvent planDone = Assert.Single(finished.Events!, e => e.Kind == RunEventKind.PlanDone);
        Assert.Equal("Every step passed its check. Independent review: 0 of 2 steps.", planDone.Detail);
    }

    [Fact]
    public async Task A_saved_plan_with_no_review_setting_does_not_ask_a_reviewer()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.AllowHubRescue);
        ApproveForReview(plan, PlanRecoveryScope.AllowHubRescue);
        Store.Update(plan.Id, saved => saved with { Review = null });

        var agent = ReviewedAgent("version 1", _ => new StepAgentReply("PASS\nLooks good.", 0, false));

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.DoesNotContain(agent.Audits, a => a.Role == PlanRunnerToolPolicy.StepReviewRole);
    }

    [Fact]
    public async Task A_second_opinion_is_skipped_at_once_and_the_log_says_the_other_machines_are_not_ready()
    {
        FleetOptions options = OptionsWithNodes(HubNode(), WorkerNode("worker-a"), WorkerNode("worker-b"));
        var health = new FleetHealthMonitor(options, new SomeNodesDownFactory("worker-b.example.test"));
        await health.GetAllAsync();

        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.WorkerOnly);
        ApproveForReview(plan, PlanRecoveryScope.WorkerOnly);

        var agent = WritingAgent("version 1");

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.DoesNotContain(agent.Audits, a => a.Role == PlanRunnerToolPolicy.StepReviewRole);
        PlanRunEvent review = Assert.Single(after.Events!, e => e.Kind == RunEventKind.StepReview && e.FailureClass == "Skipped");
        Assert.Contains("the other machines are not ready", review.Detail);
    }

    [Fact]
    public async Task With_no_other_machine_the_step_is_accepted_on_its_check_and_the_log_says_why()
    {
        FleetOptions options = OptionsWithNodes(HubNode(), WorkerNode("worker-a"));
        var health = new FleetHealthMonitor(options, new HealthyNodeFactory());

        PlanRecord plan = CreateOneStepPlan("test.txt", PlanRecoveryScope.WorkerOnly);
        ApproveForReview(plan, PlanRecoveryScope.WorkerOnly);

        var agent = WritingAgent("version 1");

        await RepairRunner(agent, _ => Pass("check"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Empty(agent.Audits);

        // StepReview event with FailureClass "Skipped"
        PlanRunEvent? review = after.Events?.FirstOrDefault(e => e.Kind == RunEventKind.StepReview && e.FailureClass == "Skipped");
        Assert.NotNull(review);
    }
}
