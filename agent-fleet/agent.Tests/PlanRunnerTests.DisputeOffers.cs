namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsDispute : PlanRunnerTestBase
{
    [Fact]
    public async Task dispute_test_is_offered_to_an_ordinary_step_while_frozen_tests_exist()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(0, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, _ => false, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.NotEmpty(fake.Sessions[1].DisputeOffers);
            Assert.All(fake.Sessions[1].DisputeOffers, offered => Assert.True(offered));
        });
    }

    [Fact]
    public async Task dispute_test_is_not_offered_to_a_tests_step_even_with_the_setting_on()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(0, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, _ => false, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.NotEmpty(fake.Sessions[0].DisputeOffers);
            Assert.All(fake.Sessions[0].DisputeOffers, offered => Assert.False(offered));
        });
    }

    [Fact]
    public async Task dispute_test_is_not_offered_to_an_ordinary_step_when_no_frozen_tests_exist()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputePlan(project, ImplementationStep("dotnet build"));
            var workspaces = NoWorkspaceRecovery();
            var fake = new FakeStepAgent((_, _, _) =>
            {
                WriteProjectFile(project, "src/limit.cs", "version 1\n");
                return Task.FromResult("Done.");
            });
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, _ => BuildPassOutput)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.NotEmpty(fake.Sessions[0].DisputeOffers);
            Assert.All(fake.Sessions[0].DisputeOffers, offered => Assert.False(offered));
        });
    }

    [Fact]
    public async Task dispute_test_is_not_offered_with_the_setting_off_even_when_frozen_tests_exist()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            Store.AddFrozenTests(setup.Plan.Id, new PlanFrozenTestSet(1, "dotnet test", [new PlanFrozenTestFile(LimitTestFile, Sha256Upper(WrongTest))]));
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(0, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, _ => false, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, _ => TestsPassOutput, enabled: false)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.NotEmpty(fake.Sessions[1].DisputeOffers);
            Assert.All(fake.Sessions.SelectMany(session => session.DisputeOffers), offered => Assert.False(offered));
        });
    }

    [Fact]
    public async Task A_dispute_on_a_step_that_was_not_offered_it_is_neither_recorded_nor_ruled_on()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputePlan(project, ImplementationStep("dotnet test"));
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, _ => true, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(0, budget.Calls);
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.TestDisputed);
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.TestRuling);
        });
    }
}
