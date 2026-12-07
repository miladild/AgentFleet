namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsDispute : PlanRunnerTestBase
{
    [Fact]
    public async Task With_no_dispute_no_ruler_is_asked_and_the_step_is_parked_as_before()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(0, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, _ => false, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(0, budget.Calls);
            Assert.DoesNotContain(after.Events!, e => e.Kind is RunEventKind.TestDisputed or RunEventKind.TestRuling);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepParked && e.FailureSignature == "check-kept-failing");
        });
    }

    [Fact]
    public async Task With_the_setting_off_a_dispute_is_ignored_and_no_ruler_is_asked()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(0, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, _ => true, budget);
            // The arbiter is off here: with test-first off a tests step is an ordinary step, so only the dispute is under test.
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"),
                enabled: false, harness: new HarnessOptions { EnableArbiter = false }).RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(0, budget.Calls);
            Assert.DoesNotContain(after.Events!, e => e.Kind is RunEventKind.TestDisputed or RunEventKind.TestRuling);
            Assert.Equal(WrongTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
        });
    }

    [Fact]
    public async Task A_second_dispute_after_a_correction_gets_no_second_ruling_and_the_step_is_not_a_suspect_test()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, _ => true, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "PASSES"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(CorrectedTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            Assert.Equal(1, budget.Calls);
            Assert.Equal(0, budget.Violations);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.TestRuling && e.Detail.Contains("not ruled on: already-ruled"));
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepParked && e.FailureSignature == "check-kept-failing");
        });
    }

    [Fact]
    public async Task A_dispute_that_names_a_failure_outside_the_frozen_tests_is_not_ruled_on()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(0, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, message => message == 0, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                command => command == "dotnet test"
                    ? TestsFailOutput + "\nFailed NewTests.brand_new_case [2 ms]"
                    : BuildPassOutput).RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(0, budget.Calls);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.TestRuling && e.Detail.Contains("not-a-frozen-test"));
        });
    }
}
