namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsDispute : PlanRunnerTestBase
{
    [Fact]
    public async Task A_disputed_test_that_the_ruler_finds_wrong_is_corrected_on_the_record_and_the_step_passes()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, message => message == 0, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(CorrectedTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.TestDisputed && e.Detail.Contains("rejects_zero"));
            PlanRunEvent ruling = Assert.Single(after.Events!, e => e.Kind == RunEventKind.TestRuling);
            Assert.Equal("TestWrong", ruling.FailureClass);
            string before = Sha256Upper(WrongTest);
            string now = Sha256Upper(CorrectedTest);
            Assert.Contains(before, ruling.Detail);
            Assert.Contains(now, ruling.Detail);
            Assert.Contains("- " + "    public void rejects_zero() { Assert.Equal(1, Limit.Check(0)); }", ruling.Detail);
            Assert.Contains("+ " + "    public void rejects_zero() { Assert.True(true); } // CORRECTED", ruling.Detail);
            Assert.Equal(now, Assert.Single(Assert.Single(after.FrozenTests!).Files).Sha256);
            Assert.Equal(1, budget.Calls);
            Assert.Equal(0, budget.Violations);
            Assert.Contains("corrected after an independent model ruled that the test was wrong", fake.Calls[2].Prompt);
        });
    }

    [Fact]
    public async Task A_dispute_is_ruled_on_with_a_cap_on_the_first_answer_and_a_shorter_cap_on_the_verdict_only_ask()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(2, call => call.Number == 1
                ? new StepAgentReply("Let me analyze this carefully. The test expects zero to be refused.", 0, false)
                : new StepAgentReply(CodeWrongRuling, 0, false));
            var fake = DisputingImplementer(project, message => message == 0, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            FakeAuditCall[] asks = fake.Audits.Where(call => call.Role == PlanRunnerToolPolicy.TestRulingRole).ToArray();
            Assert.Equal(2, asks.Length);
            Assert.Equal(1500, asks[0].MaxOutputTokens);
            Assert.Equal(400, asks[1].MaxOutputTokens);
        });
    }

    [Fact]
    public async Task A_ruling_that_the_code_is_wrong_is_fed_back_once_and_a_second_dispute_gets_no_second_ruling()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(CodeWrongRuling, 0, false));
            var fake = DisputingImplementer(project, _ => true, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(WrongTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            Assert.Equal(1, budget.Calls);
            Assert.Equal(0, budget.Violations);
            List<PlanRunEvent> rulings = after.Events!.Where(e => e.Kind == RunEventKind.TestRuling).ToList();
            Assert.Equal(["CodeWrong", "NotDue"], rulings.Select(e => e.FailureClass));
            Assert.Contains("An independent model read the disputed test and found it right: The limit must refuse zero before it counts the call.",
                fake.Calls[2].Prompt);
            Assert.Contains(rulings, e => e.Detail.Contains("not ruled on: already-ruled"));
        });
    }

    [Fact]
    public async Task A_correction_the_guard_refuses_changes_nothing_and_is_logged()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply("VERDICT: TEST-WRONG\nFILE: src/limit.cs\n```\nthe ruler's own code\n```", 0, false));
            var fake = DisputingImplementer(project, message => message == 0, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(WrongTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            Assert.DoesNotContain("the ruler's own code", File.ReadAllText(Path.Combine(project, "src", "limit.cs")));
            Assert.Equal("Refused", Assert.Single(after.Events!, e => e.Kind == RunEventKind.TestRuling).FailureClass);
            Assert.Equal(Sha256Upper(WrongTest), Assert.Single(Assert.Single(after.FrozenTests!).Files).Sha256);
        });
    }

    [Fact]
    public async Task A_ruler_that_found_the_test_right_does_not_park_the_step_as_a_suspect_test()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(CodeWrongRuling, 0, false));
            var fake = DisputingImplementer(project, _ => true, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(1, budget.Calls);
            Assert.Equal(0, budget.Violations);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepParked && e.FailureSignature == "check-kept-failing");
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.StepParked && e.FailureSignature == "test-suspect");
        });
    }
}
