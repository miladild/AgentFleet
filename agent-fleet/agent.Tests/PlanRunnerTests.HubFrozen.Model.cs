using System.Text;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsHubFrozen : PlanRunnerTestBase
{
    [Fact]
    public async Task On_the_hub_a_write_to_a_frozen_test_is_refused_inside_the_model_attempt_and_the_file_stays_accepted()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            string test = Path.Combine(project, "tests", "LimitTests.cs");
            var setup = HubPlan(project, TestsStep(), ImplementationStep());
            var refusals = new List<string>();
            var seenAtCheck = new List<string>();
            int testRuns = 0;
            var fake = CappedAgent(call =>
            {
                if (call == 0) return Task.FromResult(WriteAndReturn(project, "tests/LimitTests.cs", AcceptedTestText));
                refusals.Add(WorkspaceTools.WriteFileAsync(test, ChangedTestText, default).GetAwaiter().GetResult());
                refusals.Add(WorkspaceTools.EditFileAsync(test, "public", "private", null, default).GetAwaiter().GetResult());
                refusals.Add(WorkspaceTools.DeleteFile(test));
                return Task.FromResult("Done.");
            });
            var runner = HubFrozenRunner(new WriterAgent(fake), command =>
            {
                if (command == "dotnet test") return ++testRuns == 1 ? TestsFailOutput : TestsPassOutput;
                seenAtCheck.Add(File.ReadAllText(test));
                return BuildPassOutput;
            });

            await runner.RunPlanAsync(setup.Id, default).WaitAsync(HubFrozenTimeLimit);

            PlanRecord after = Store.Get(setup.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal([FrozenTestFiles.RefusalMessage, FrozenTestFiles.RefusalMessage, FrozenTestFiles.RefusalMessage], refusals);
            Assert.Equal(AcceptedTestText, Assert.Single(seenAtCheck));
        });
    }

    [Fact]
    public async Task On_the_hub_a_test_file_the_tests_step_writes_itself_is_not_refused_before_it_is_frozen()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            string other = Path.Combine(project, "tests", "Other.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(other)!);
            File.WriteAllText(other, "other\n");
            PlanRecord setup = HubPlan(project, TestsStep(), ImplementationStep());
            Store.AddFrozenTests(setup.Id, new PlanFrozenTestSet(0, "dotnet test --other",
                [new PlanFrozenTestFile("tests/Other.cs", Sha256Hex("other\n"))]));
            string written = "";
            var fake = CappedAgent(call =>
            {
                if (call != 0) return Task.FromResult("Done.");
                written = WorkspaceTools.WriteFileAsync(Path.Combine(project, "tests", "LimitTests.cs"), AcceptedTestText, default).GetAwaiter().GetResult();
                return Task.FromResult("Done.");
            });
            int testRuns = 0;
            await HubFrozenRunner(new WriterAgent(fake), command => command switch
            {
                "dotnet test" => ++testRuns == 1 ? TestsFailOutput : TestsPassOutput,
                "dotnet test --other" => TestsPassOutput,
                _ => BuildPassOutput,
            }).RunPlanAsync(setup.Id, default).WaitAsync(HubFrozenTimeLimit);

            PlanRecord after = Store.Get(setup.Id)!;
            Assert.StartsWith("Wrote", written, StringComparison.Ordinal);
            Assert.Contains(after.FrozenTests!, set => set.StepId == 1);
        });
    }

    [Fact]
    public async Task On_the_hub_the_accepted_test_bytes_are_kept_in_the_plan_storage_under_their_hash()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = HubPlan(project, TestsStep(), ImplementationStep());
            var fake = CappedAgent(call => Task.FromResult(call == 0 ? WriteAndReturn(project, "tests/LimitTests.cs", AcceptedTestText) : "Done."));
            int testRuns = 0;
            await HubFrozenRunner(new WriterAgent(fake), command => command == "dotnet test" ? (++testRuns == 1 ? TestsFailOutput : TestsPassOutput) : BuildPassOutput)
                .RunPlanAsync(setup.Id, default).WaitAsync(HubFrozenTimeLimit);

            PlanRecord after = Store.Get(setup.Id)!;
            PlanFrozenTestFile file = Assert.Single(Assert.Single(after.FrozenTests!).Files);
            Assert.Equal(AcceptedTestText, Encoding.UTF8.GetString(Store.ReadFrozenContent(setup.Id, file.Sha256)!));
        });
    }
}
