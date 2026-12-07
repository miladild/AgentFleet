namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsDispute : PlanRunnerTestBase
{
    [Fact]
    public async Task A_ruler_with_no_clear_verdict_is_asked_at_most_twice_for_the_step()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            // Two asks, each a first reply and a request for the verdict alone: four calls.
            var budget = new RulingBudget(4, _ => new StepAgentReply("I am not sure which one is wrong.", 0, false));
            var fake = DisputingImplementer(project, _ => true, budget, disputeFreshConversations: true);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(4, budget.Calls);
            Assert.Equal(0, budget.Violations);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.TestRuling && e.Detail.Contains("not ruled on: too-many-asks"));
        });
    }

    [Fact]
    public async Task Two_refused_corrections_end_the_asks_for_the_step()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(2, _ => new StepAgentReply("VERDICT: TEST-WRONG\nFILE: src/limit.cs\n```\nnot a test\n```", 0, false));
            var fake = DisputingImplementer(project, _ => true, budget, disputeFreshConversations: true);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(2, budget.Calls);
            Assert.Equal(0, budget.Violations);
            Assert.Equal(2, after.Events!.Count(e => e.Kind == RunEventKind.TestRuling && e.FailureClass == "Refused"));
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.TestRuling && e.Detail.Contains("not ruled on: too-many-asks"));
        });
    }

    [Fact]
    public async Task An_unreachable_ruler_does_not_count_toward_the_asks()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(int.MaxValue, _ => throw new InvalidOperationException("the ruler is down"));
            var fake = DisputingImplementer(project, _ => true, budget, disputeFreshConversations: true);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.True(after.Events!.Count(e => e.Kind == RunEventKind.TestRuling && e.FailureClass == "Unavailable") >= 3);
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.TestRuling && e.Detail.Contains("too-many-asks"));
            Assert.True(budget.Calls >= 3);
        });
    }
}
