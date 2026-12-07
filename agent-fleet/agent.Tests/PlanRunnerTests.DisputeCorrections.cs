using System.Text;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsDispute : PlanRunnerTestBase
{
    [Fact]
    public async Task A_correction_written_over_a_byte_order_mark_keeps_the_mark()
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = DisputingImplementer(project, message => message == 0, budget, testFile: "\uFEFF" + WrongTest);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            byte[] bytes = File.ReadAllBytes(Path.Combine(project, "tests", "LimitTests.cs"));
            Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));
            Assert.Equal(CorrectedTest, Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_correction_keeps_the_line_endings_of_the_file_it_replaces(bool crlf)
    {
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ => new StepAgentReply(TestWrongRuling, 0, false));
            string testFile = crlf ? WrongTest.Replace("\n", "\r\n", StringComparison.Ordinal) : WrongTest;
            var fake = DisputingImplementer(project, message => message == 0, budget, testFile: testFile);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            string expected = crlf ? CorrectedTest.Replace("\n", "\r\n", StringComparison.Ordinal) : CorrectedTest;
            Assert.Equal(expected, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
        });
    }

    [Fact]
    public async Task A_frozen_file_changed_while_the_ruler_was_working_is_not_overwritten_by_the_correction()
    {
        const string changedElsewhere = "public class LimitTests\n{\n    [Fact]\n    public void rejects_zero() { Assert.Equal(1, Limit.Check(0)); } // CHANGED ELSEWHERE\n}\n";
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            var workspaces = NoWorkspaceRecovery();
            var budget = new RulingBudget(1, _ =>
            {
                File.WriteAllText(Path.Combine(project, "tests", "LimitTests.cs"), changedElsewhere);
                return new StepAgentReply(TestWrongRuling, 0, false);
            });
            var fake = DisputingImplementer(project, message => message == 0, budget);
            await FrozenRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(1, budget.Calls);
            // The correction was not written; the step then runs on the hub, which puts the accepted bytes back before the check.
            Assert.DoesNotContain("CORRECTED", File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")), StringComparison.Ordinal);
            Assert.Equal("Refused", Assert.Single(after.Events!, e => e.Kind == RunEventKind.TestRuling).FailureClass);
            Assert.Equal(Sha256Upper(WrongTest), Assert.Single(Assert.Single(after.FrozenTests!).Files).Sha256);
        });
    }
}
