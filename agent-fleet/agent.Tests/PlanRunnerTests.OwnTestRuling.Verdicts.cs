namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsOwnTest : PlanRunnerTestBase
{
    [Fact]
    public async Task A_test_the_step_wrote_that_keeps_failing_is_ruled_on_after_two_rounds_and_a_correction_lets_the_step_pass()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(CorrectedTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            Assert.Equal(1, budget.Calls);
            Assert.Equal(0, budget.Violations);
            PlanRunEvent ruling = Assert.Single(after.Events!, e => e.Kind == RunEventKind.TestRuling);
            Assert.Equal("TestWrong", ruling.FailureClass);
            Assert.Contains("failed 2 rounds in a row on tests the step wrote", ruling.Detail);
            Assert.Contains("+ " + "    public void rejects_zero() { Assert.True(true); } // CORRECTED", ruling.Detail);
            Assert.Equal(2, after.Events!.TakeWhile(e => e != ruling).Count(e => e.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed));
            // The corrected test passes the check, so the step is checked again without asking its model for another round.
            // Measured: such a round took eight minutes and changed nothing.
            Assert.Equal(2, fake.Calls.Count);
            Assert.Contains(after.Events!.SkipWhile(e => e != ruling), e => e.Kind == RunEventKind.CheckPassed);
            Assert.Null(after.FrozenTests);
        });
    }

    [Fact]
    public async Task A_correction_that_leaves_the_check_failing_the_same_way_is_undone_before_the_next_round()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(2, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "NEVER"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(WrongTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            PlanRunEvent[] rulings = after.Events!.Where(e => e.Kind == RunEventKind.TestRuling).ToArray();
            Assert.NotEmpty(rulings);
            Assert.All(rulings, ruling => Assert.Equal("Undone", ruling.FailureClass));
            Assert.Contains("with its correction the check still fails", rulings[0].Detail);
            Assert.DoesNotContain(fake.Calls, call => call.Prompt.Contains("ruled that the failing test this step wrote was wrong", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task A_correction_that_makes_another_test_fail_is_undone()
    {
        // Measured: a correction dropped an import that a passing test still used, and nothing caught it.
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            const string otherFails = "Exit code: 1\n  Failed Limits.reads_the_file [1 ms]\nFailed! - Failed: 1, Passed: 0, Skipped: 0, Total: 1";
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, command => command != "dotnet test"
                    ? BuildPassOutput
                    : File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")).Contains("CORRECTED", StringComparison.Ordinal) ? otherFails : TestsFailOutput)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(WrongTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            PlanRunEvent ruling = after.Events!.First(e => e.Kind == RunEventKind.TestRuling);
            Assert.Equal("Undone", ruling.FailureClass);
            Assert.Contains("tests that did not fail before (Limits.reads_the_file", ruling.Detail);
        });
    }

    [Fact]
    public async Task A_ruling_that_the_code_is_wrong_is_fed_back_and_the_test_is_left_as_it_is()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(1, _ => new StepAgentReply(CodeWrongRuling, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(WrongTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
            Assert.Equal(1, budget.Calls);
            Assert.Equal(0, budget.Violations);
            Assert.Equal("CodeWrong", Assert.Single(after.Events!, e => e.Kind == RunEventKind.TestRuling).FailureClass);
            Assert.Contains(fake.Calls, call => call.Prompt.Contains("found it right, so the code must change: The limit must refuse zero", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task A_ruling_that_the_code_is_wrong_stays_in_every_later_round_of_the_step()
    {
        // Measured: the ruler named the exact fix, the next round's answer ended without a tool call, and the seven rounds after it
        // never saw the ruling again.
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(1, _ => new StepAgentReply(CodeWrongRuling, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            int checks = 0;
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command != "dotnet test" ? BuildPassOutput : ++checks < 6 ? TestsFailOutput : TestsPassOutput, roundsPerRung: 3)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.True(fake.Calls.Count >= 6, $"only {fake.Calls.Count} rounds ran");
            Assert.All(fake.Calls.Skip(3), call =>
                Assert.Contains("found it right, so the code must change: The limit must refuse zero", call.Prompt, StringComparison.Ordinal));
        });
    }
}
