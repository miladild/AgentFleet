namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsOwnTest : PlanRunnerTestBase
{
    [Fact]
    public async Task A_failing_test_the_step_did_not_create_is_never_ruled_on()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            // The test file was in the project before the step began: a failure in it is a regression, the code's to fix.
            WriteProjectFile(project, LimitTestFile, WrongTest);
            await TestGit.RunShellAsync("git add -A && git commit -q -m tests", project, default);
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(0, _ => new StepAgentReply(TestWrongRuling, 0, false));
            int calls = 0;
            var fake = new FakeStepAgent((_, _, _) =>
            {
                WriteProjectFile(project, "src/limit.cs", $"version {++calls}\n");
                return Task.FromResult("Done.");
            })
            {
                Auditor = call => call.Role == PlanRunnerToolPolicy.TestRulingRole ? budget.Answer(call) : new StepAgentReply("The check is sound.", 0, false)
            };
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"))
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(0, budget.Calls);
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.TestRuling);
            Assert.Equal(WrongTest, File.ReadAllText(Path.Combine(project, "tests", "LimitTests.cs")));
        });
    }

    [Fact]
    public async Task With_the_arbiter_off_no_ruler_is_asked()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(0, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health, CheckReadsTheTestFile(project, "CORRECTED"),
                new HarnessOptions(EnableArbiter: false)).RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(0, budget.Calls);
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.TestRuling);
        });
    }

    [Fact]
    public async Task A_compiler_error_next_to_the_failing_test_is_the_codes_and_no_ruler_is_asked()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = DisputePlan(project, StepWithItsOwnTest());
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(0, _ => new StepAgentReply(TestWrongRuling, 0, false));
            var fake = WritesItsOwnTest(project, budget);
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                command => command == "dotnet test" ? TestsFailOutput + "\nsrc/limit.cs(3,1): error CS1002: ; expected" : BuildPassOutput)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            Assert.Equal(0, budget.Calls);
        });
    }

    [Theory]
    [InlineData("Failed Limits.rejects_zero [1 ms]", true)]
    [InlineData("Failed Limits.rejects_zero [1 ms]\nFailed Other.something_else [1 ms]", false)]
    [InlineData("", false)]
    public void Only_a_failure_every_item_of_which_names_a_test_in_the_steps_own_files_counts(string output, bool expected)
    {
        Assert.Equal(expected, TestRulingCoordinator.OnlyOwnTestsFail("Exit code: 1\n" + output, [new TestFileText(LimitTestFile, WrongTest)]));
        Assert.False(TestRulingCoordinator.OnlyOwnTestsFail("Exit code: 1\n" + output, []));
    }

    // A tests step writes tests of its own, so after rounds failing only on them an independent model rules on them too. This holds
    // with test-first off, where the tests step is an ordinary step.
    [Fact]
    public async Task A_tests_step_whose_own_tests_keep_failing_is_ruled_on_after_two_rounds_with_test_first_off()
    {
        const string edgeFile = "tests/LimitEdgeTests.cs";
        const string edgeTest = "public class LimitEdgeTests\n{\n    [Fact]\n    public void rejects_negative() { Assert.Equal(1, Limit.Check(-1)); }\n}\n";
        const string twoFailOutput = "Exit code: 1\n  Failed Limits.rejects_zero [1 ms]\n  Failed LimitEdges.rejects_negative [1 ms]\nFailed! - Failed: 2, Passed: 0, Skipped: 0, Total: 2";
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var step = new PlanStepInput("Write the limit tests", "Cover zero and negative input", [LimitTestFile, edgeFile], "dotnet test", "standard",
                Kind: "tests");
            var setup = DisputePlan(project, step);
            var workspaces = CleanWorkspaces();
            var budget = new RulingBudget(1, _ => new StepAgentReply(CodeWrongRuling, 0, false));
            int calls = 0;
            var fake = new FakeStepAgent((_, _, _) =>
            {
                if (calls++ == 0)
                {
                    WriteProjectFile(project, LimitTestFile, WrongTest);
                    WriteProjectFile(project, edgeFile, edgeTest);
                }

                return Task.FromResult("Done.");
            })
            {
                Auditor = call => call.Role == PlanRunnerToolPolicy.TestRulingRole
                    ? budget.Answer(call)
                    : new StepAgentReply("The check is sound.", 0, false)
            };
            await OwnTestRunner(new RulingAgent(fake), workspaces, setup.Options, setup.Health,
                    command => command == "dotnet test" ? twoFailOutput : BuildPassOutput)
                .RunPlanAsync(setup.Plan.Id, default).WaitAsync(DisputeTimeLimit);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            PlanRunEvent ruling = after.Events!.First(e => e.Kind == RunEventKind.TestRuling);
            Assert.True(budget.Calls >= 1);
            Assert.Contains("failed 2 rounds in a row on tests the step wrote", ruling.Detail);
        });
    }
}
