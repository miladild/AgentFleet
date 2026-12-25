using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// Runner-level tests of frozen test files: the freeze when a tests step is accepted, the restore before a check, the feedback
// that names a restored file, and the rule that the implementation step must pass the frozen tests.
public sealed partial class PlanRunnerTestsFrozenTests : PlanRunnerTestBase
{
    private static PlanStepInput OtherStep() => new("Implement the other part", "Keep the other part working", ["src/other.cs"], "dotnet build", "standard");

    // The writer writes one of the named files per call, in order, and the last one again after that.
    private static FakeStepAgent WritesFilesInTurn(string project, params string[] files)
    {
        int call = 0;
        return new FakeStepAgent((_, _, _) =>
        {
            WriteProjectFile(project, files[Math.Min(call++, files.Length - 1)], "content\n");
            return Task.FromResult("Done.");
        });
    }

    [Fact]
    public async Task A_model_whose_fixed_tests_stay_red_is_told_that_two_of_them_may_contradict_each_other()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(), ImplementationStep());
            int call = 0;
            var fake = new FakeStepAgent((_, _, _) =>
            {
                WriteProjectFile(project, ++call == 1 ? "tests/LimitTests.cs" : "src/limit.cs", $"round {call}\n");
                return Task.FromResult("Done.");
            });
            await FrozenRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover), setup.Options, setup.Health,
                command => TestsFailOutput).RunPlanAsync(setup.Plan.Id, default);

            string[] prompts = [.. fake.Calls.Skip(1).Select(sent => sent.Prompt)];
            Assert.DoesNotContain(prompts.Take(2), prompt => prompt.Contains(TestDispute.WhenTheSameTestsStayRed, StringComparison.Ordinal));
            Assert.Contains(prompts.Skip(2), prompt => prompt.Contains(TestDispute.WhenTheSameTestsStayRed, StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task Frozen_implementation_step_is_accepted_when_the_frozen_tests_pass_and_the_tests_are_frozen()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(), ImplementationStep());
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var fake = WritesFilesInTurn(project, "tests/LimitTests.cs", "src/limit.cs");
            int testRuns = 0;
            await FrozenRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                command => command == "dotnet test" ? (++testRuns == 1 ? TestsFailOutput : TestsPassOutput) : BuildPassOutput)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(2, testRuns);
            PlanFrozenTestSet set = Assert.Single(after.FrozenTests!);
            Assert.Equal(1, set.StepId);
            Assert.Equal("dotnet test", set.Command);
            Assert.Equal("tests/LimitTests.cs", Assert.Single(set.Files).Path);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.FrozenTests && e.Detail.Contains("tests/LimitTests.cs"));
        });
    }

    [Theory]
    [InlineData(TestsFailOutput, "the fixed tests still fail")]
    [InlineData("Exit code: 0\nNo test is available in project", "did not run")]
    public async Task Frozen_implementation_step_is_refused_when_the_frozen_tests_fail_or_do_not_run(string frozenOutput, string reason)
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(), ImplementationStep());
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var fake = WritesFilesInTurn(project, "tests/LimitTests.cs", "src/limit.cs");
            int testRuns = 0;
            await FrozenRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                command => command == "dotnet test" ? (++testRuns == 1 ? TestsFailOutput : frozenOutput) : BuildPassOutput)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.NotEqual(StepStatus.Done, after.Steps[1].Status);
            Assert.Contains(fake.Calls, call => call.Prompt.Contains(reason));
        });
    }

    [Fact]
    public async Task Frozen_tests_are_run_only_for_the_implementation_step()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(), ImplementationStep(), OtherStep());
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var fake = WritesFilesInTurn(project, "tests/LimitTests.cs", "src/limit.cs", "src/other.cs");
            int testRuns = 0;
            await FrozenRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                command => command == "dotnet test" ? (++testRuns == 1 ? TestsFailOutput : TestsPassOutput) : BuildPassOutput)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(2, testRuns);
        });
    }

    [Fact]
    public async Task Frozen_files_are_restored_before_the_check_and_the_next_round_names_them()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(), ImplementationStep());
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var restores = new List<string>();
            workspaces.FrozenRestore = () =>
            {
                restores.Add("restore");
                return restores.Count == 1 ? ["tests/LimitTests.cs"] : [];
            };
            var fake = WritesFilesInTurn(project, "tests/LimitTests.cs", "src/limit.cs", "src/limit.cs");
            int buildRuns = 0;
            int testRuns = 0;
            int restoresBeforeBuild = -1;
            await FrozenRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                command =>
                {
                    if (command == "dotnet test") return ++testRuns == 1 ? TestsFailOutput : TestsPassOutput;
                    if (++buildRuns == 1)
                    {
                        restoresBeforeBuild = restores.Count;
                        return BuildFailOutput;
                    }

                    return BuildPassOutput;
                }).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.True(restoresBeforeBuild >= 1, "the frozen files must be restored before the check runs");
            Assert.Contains("These fixed test files were changed and have been put back; change the code, not the tests: tests/LimitTests.cs",
                fake.Calls[2].Prompt);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.FrozenTests && e.Detail.Contains("tests/LimitTests.cs"));
        });
    }

    [Fact]
    public async Task With_the_setting_off_no_frozen_set_is_made_and_no_frozen_test_is_run_or_restored()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(), ImplementationStep());
            Store.AddFrozenTests(setup.Plan.Id, new PlanFrozenTestSet(1, "dotnet test", [new PlanFrozenTestFile("tests/LimitTests.cs", "00")]));
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            int restores = 0;
            workspaces.FrozenRestore = () => { restores++; return []; };
            var fake = WritesFilesInTurn(project, "tests/LimitTests.cs", "src/limit.cs");
            int testRuns = 0;
            await FrozenRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                command => command == "dotnet test" ? (++testRuns == 1 ? TestsPassOutput : TestsFailOutput) : BuildPassOutput,
                enabled: false).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(1, testRuns);
            Assert.Equal(0, restores);
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.FrozenTests);
        });
    }

    private static PlanStepInput OtherTestsStep(string verify = "dotnet test --other") =>
        new("Write the other tests", "Cover the other part", ["tests/OtherTests.cs"], verify, "standard", Kind: "tests");

    [Fact]
    public async Task Every_frozen_set_must_pass_when_two_tests_steps_name_the_same_implementation_step_and_one_fails()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(), OtherTestsStep(), ImplementationStep());
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var fake = WritesFilesInTurn(project, "tests/LimitTests.cs", "tests/OtherTests.cs", "src/limit.cs");
            int limitRuns = 0;
            await FrozenRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                command => command switch
                {
                    "dotnet test" => ++limitRuns == 1 ? TestsFailOutput : TestsPassOutput,
                    "dotnet test --other" => TestsFailOutput,
                    _ => BuildPassOutput,
                }).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.NotEqual(StepStatus.Done, after.Steps[2].Status);
            Assert.Contains(fake.Calls, call => call.Prompt.Contains("the fixed tests still fail. Make `dotnet test --other` pass"));
        });
    }

    [Fact]
    public async Task Every_frozen_set_is_run_and_the_implementation_step_is_accepted_when_all_of_them_pass()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(), OtherTestsStep(), ImplementationStep());
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var fake = WritesFilesInTurn(project, "tests/LimitTests.cs", "tests/OtherTests.cs", "src/limit.cs");
            int limitRuns = 0, otherRuns = 0;
            await FrozenRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                command => command switch
                {
                    "dotnet test" => ++limitRuns == 1 ? TestsFailOutput : TestsPassOutput,
                    "dotnet test --other" => ++otherRuns == 1 ? TestsFailOutput : TestsPassOutput,
                    _ => BuildPassOutput,
                }).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(2, limitRuns);
            Assert.Equal(2, otherRuns);
        });
    }

    [Fact]
    public async Task Two_frozen_sets_with_the_same_command_run_that_command_once()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(), OtherTestsStep("dotnet test"), ImplementationStep());
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var fake = WritesFilesInTurn(project, "tests/LimitTests.cs", "tests/OtherTests.cs", "src/limit.cs");
            int testRuns = 0;
            await FrozenRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                command => command == "dotnet test" ? (++testRuns <= 2 ? TestsFailOutput : TestsPassOutput) : BuildPassOutput)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(2, after.FrozenTests!.Count);
            Assert.Equal(3, testRuns);
        });
    }

    [Fact]
    public async Task A_step_that_names_only_a_test_file_is_not_held_to_the_frozen_tests_but_a_code_step_after_it_is()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep(),
                new PlanStepInput("Add the test helpers", "Shared helpers for the tests", ["tests/Helpers.cs"], "dotnet build", "standard"),
                new PlanStepInput("Implement limits", "Reject zero", ["src/limits.cs"], "dotnet build", "standard"));
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var fake = WritesFilesInTurn(project, "tests/LimitTests.cs", "tests/Helpers.cs", "src/limits.cs");
            await FrozenRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                command => command == "dotnet test" ? TestsFailOutput : BuildPassOutput).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(StepStatus.Done, after.Steps[1].Status);
            Assert.NotEqual(StepStatus.Done, after.Steps[2].Status);
            Assert.Contains(fake.Calls, call => call.Prompt.Contains("the fixed tests still fail"));
        });
    }
}
