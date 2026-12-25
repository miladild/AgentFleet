namespace AgentFleet.Tests;

/// <summary>
/// Fixed tests that stay red: a second model says whether a test or the code is wrong. Wrong tests go back to their writer once, and the
/// code that was written against them is taken away; right tests stay, and the step's model is told what its code still has to do.
/// </summary>
public sealed class PlanRunnerTestsFixedTestsReview : PlanRunnerTestBase
{
    private const string TestIsWrong = "MISSING | rejects_zero: it demands 1 for zero | Assert.Equal(1, Limit.Check(0)), and the step's text refuses zero\nRESULT: FAIL";
    private const string TestIsRight = "OK | rejects_zero | the test is right: Limit.Check in src/limit.cs has to refuse zero\nRESULT: PASS";
    private const string Agreement = "OK | it agrees | 1\nRESULT: PASS";
    private static readonly string CorrectedTest = WrongTest.Replace("Equal(1,", "Equal(0,", StringComparison.Ordinal);

    private sealed record Outcome(PlanRecord Plan, FakeStepAgent Agent, string TestText)
    {
        public IEnumerable<PlanRunEvent> Of(string kind) => Plan.Events!.Where(runEvent => runEvent.Kind == kind);

        public int Questions => Agent.Audits.Count(IsQuestion);
    }

    private static bool IsQuestion(FakeAuditCall audit) => audit.Message.Contains("find out who is wrong", StringComparison.Ordinal);

    private static bool IsTestsReview(FakeAuditCall audit) => audit.Message.Contains("two lines demand different values for the same thing", StringComparison.Ordinal);

    // A tests step that writes a wrong test and corrects it when it is told to, and a code step whose check passes with the corrected test and code.
    private async Task<Outcome> RunAsync(string answer, string review = PlanSecondOpinion.Auto, bool corrects = true, string? testsReview = null)
    {
        Outcome? outcome = null;
        await WithGitProjectAsync(async project =>
        {
            var setup = DisputeWithTests(project);
            Store.Update(setup.Plan.Id, current => current with { Review = review });
            string testPath = Path.Combine(project, "tests", "LimitTests.cs");
            int calls = 0;
            var agent = new FakeStepAgent((prompt, _, _) =>
            {
                if (calls++ == 0) WriteProjectFile(project, LimitTestFile, WrongTest);
                else if (prompt.Contains("Your tests were accepted and fixed", StringComparison.Ordinal))
                    WriteProjectFile(project, LimitTestFile, corrects ? CorrectedTest : WrongTest + $"// {calls}\n");
                else if (prompt.Contains("The tests must still fail while the feature is missing", StringComparison.Ordinal))
                    WriteProjectFile(project, LimitTestFile, WrongTest + $"// {calls}\n");
                else WriteProjectFile(project, "src/limit.cs", $"version {calls}\n");
                return Task.FromResult("Done.");
            })
            {
                Auditor = audit => new StepAgentReply(IsQuestion(audit) ? answer : IsTestsReview(audit) ? testsReview ?? Agreement : Agreement, 0, false)
            };
            string Check(string command) => command != "dotnet test" ? BuildPassOutput
                : File.ReadAllText(testPath) == CorrectedTest && File.ReadAllText(Path.Combine(project, "src", "limit.cs")).StartsWith("version", StringComparison.Ordinal) ? TestsPassOutput : TestsFailOutput;
            await FrozenRunner(new DisputeAgent(agent), NoWorkspaceRecovery(), setup.Options, setup.Health, Check)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);
            outcome = new Outcome(Store.Get(setup.Plan.Id)!, agent, File.ReadAllText(testPath));
        });
        return outcome!;
    }

    [Fact]
    public async Task A_wrong_fixed_test_goes_back_to_its_writer_and_the_plan_gets_done()
    {
        Outcome run = await RunAsync(TestIsWrong);

        Assert.All(run.Plan.Steps, step => Assert.Equal(StepStatus.Done, step.Status));
        Assert.Equal(CorrectedTest, run.TestText);
        Assert.Equal("TestsWrong", Assert.Single(run.Of(RunEventKind.FixedTestsReview)).FailureClass);
        Assert.Equal([2, 1], run.Of(RunEventKind.StepRetried).Select(runEvent => runEvent.StepId));
        Assert.Equal(Sha256Upper(CorrectedTest), Assert.Single(Assert.Single(run.Plan.FrozenTests!).Files).Sha256);
    }

    [Fact]
    public async Task Tests_whose_last_version_nobody_read_are_questioned_at_their_first_failure()
    {
        Outcome trusted = await RunAsync(TestIsWrong);
        Outcome doubted = await RunAsync(TestIsWrong, testsReview: "MISSING | rejects_zero: demanded twice | two values\nRESULT: FAIL");

        Assert.Equal(2, RoundsBeforeTheQuestion(trusted));
        Assert.Equal(1, RoundsBeforeTheQuestion(doubted));
    }

    private static int RoundsBeforeTheQuestion(Outcome run) => run.Of(RunEventKind.AttemptEnded).Count(runEvent =>
        runEvent.StepId == 2 && runEvent.AtUtc <= run.Of(RunEventKind.FixedTestsReview).First().AtUtc);

    [Fact]
    public async Task The_question_shows_the_fixed_test_the_code_and_the_failure()
    {
        Outcome run = await RunAsync(TestIsWrong);

        string question = run.Agent.Audits.Single(IsQuestion).Message;
        Assert.Contains("Assert.Equal(1, Limit.Check(0))", question, StringComparison.Ordinal);
        Assert.Contains("=== src/limit.cs ===", question, StringComparison.Ordinal);
        Assert.Contains("rejects_zero", question[question.IndexOf("which failed", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_code_step_starts_afresh_without_the_failures_of_the_wrong_test()
    {
        Outcome run = await RunAsync(TestIsWrong);

        Assert.DoesNotContain("Failed Limits.rejects_zero", run.Agent.Calls[^1].Prompt, StringComparison.Ordinal);
        Assert.Equal(1, run.Plan.Steps[1].Attempts);
    }

    [Fact]
    public async Task A_right_test_stays_fixed_and_the_model_is_told_what_its_code_has_to_do()
    {
        Outcome run = await RunAsync(TestIsRight);

        Assert.Equal(WrongTest, run.TestText);
        Assert.Equal("TestsRight", Assert.Single(run.Of(RunEventKind.FixedTestsReview)).FailureClass);
        Assert.Contains(run.Agent.Calls, call => call.Prompt.Contains("Limit.Check in src/limit.cs has to refuse zero", StringComparison.Ordinal));
        Assert.Contains(run.Of(RunEventKind.StepParked), runEvent => runEvent.FailureSignature == "check-kept-failing");
    }

    [Fact]
    public async Task Tests_are_opened_again_only_once_and_then_the_step_is_parked_with_the_test_named()
    {
        Outcome run = await RunAsync(TestIsWrong, corrects: false);

        Assert.Equal(2, run.Questions);
        Assert.Equal(2, run.Of(RunEventKind.StepRetried).Count());
        Assert.Contains(run.Of(RunEventKind.StepParked), runEvent => runEvent.FailureSignature == "test-suspect");
    }

    [Fact]
    public async Task Without_the_second_opinion_nobody_is_asked()
    {
        Outcome run = await RunAsync(TestIsWrong, review: PlanSecondOpinion.Off);

        Assert.Equal(0, run.Questions);
        Assert.Equal(WrongTest, run.TestText);
    }
}
