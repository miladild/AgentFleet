namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsDispute : PlanRunnerTestBase
{
    [Fact]
    public async Task With_no_dispute_nothing_is_recorded_and_the_step_is_parked_as_before()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var fake = DisputingImplementer(project, _ => false);
            await FrozenRunner(new DisputeAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.TestDisputed);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepParked && e.FailureSignature == "check-kept-failing");
        });
    }

    [Fact]
    public async Task With_the_setting_off_a_dispute_is_ignored()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var fake = DisputingImplementer(project, _ => true);
            await FrozenRunner(new DisputeAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"),
                enabled: false).RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.TestDisputed);
            Assert.Equal(WrongTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
        });
    }

    [Fact]
    public async Task A_dispute_is_recorded_the_test_is_not_changed_and_the_step_is_parked_as_a_suspect_test()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var fake = DisputingImplementer(project, message => message == 0);
            await FrozenRunner(new DisputeAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(WrongTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            Assert.Equal(Sha256Upper(WrongTest), Assert.Single(Assert.Single(after.FrozenTests!).Files).Sha256);
            Assert.Contains("Reason: the test expects zero to be accepted", Assert.Single(after.Events!, e => e.Kind == RunEventKind.TestDisputed).Detail);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepParked && e.FailureSignature == "test-suspect");
        });
    }

    [Fact]
    public async Task A_dispute_that_names_a_failure_outside_the_frozen_tests_does_not_make_the_test_a_suspect()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var fake = DisputingImplementer(project, message => message == 0);
            await FrozenRunner(new DisputeAgent(fake), workspaces, setup.Options, setup.Health,
                command => command == "dotnet test"
                    ? TestsFailOutput + "\nFailed NewTests.brand_new_case [2 ms]"
                    : BuildPassOutput).RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.TestDisputed);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepParked && e.FailureSignature == "check-kept-failing");
        });
    }
}
