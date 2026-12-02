using System.Text;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Theory]
    [InlineData(true, AcceptedTestText)]
    [InlineData(false, ChangedTestText)]
    public async Task Before_a_worker_is_staged_the_hub_copy_of_a_frozen_test_is_healed_from_the_accepted_bytes(bool stored, string expectedAtStage)
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            string test = Path.Combine(project, "tests", "LimitTests.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(test)!);
            File.WriteAllText(test, ChangedTestText);
            var setup = WorkerPlan(project, ImplementationStep());
            string hash = Sha256Hex(AcceptedTestText);
            if (stored) Store.SaveFrozenContent(setup.Plan.Id, Encoding.UTF8.GetBytes(AcceptedTestText));
            Store.AddFrozenTests(setup.Plan.Id, new PlanFrozenTestSet(0, "dotnet test", [new PlanFrozenTestFile("tests/LimitTests.cs", hash)]));
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []));
            string? seenAtStage = null;
            var probe = new StagingProbe(workspaces, () => seenAtStage ??= File.ReadAllText(test));
            var fake = CappedAgent(_ => Task.FromResult("Done."));
            await HubFrozenRunner(new WriterAgent(fake), command => command == "dotnet test" ? TestsPassOutput : BuildPassOutput,
                probe, options: setup.Options, health: setup.Health).RunPlanAsync(setup.Plan.Id, default).WaitAsync(HubFrozenTimeLimit);

            Assert.Equal(expectedAtStage, seenAtStage);
        });
    }

    [Fact]
    public async Task With_the_setting_off_a_hub_write_to_a_frozen_test_is_allowed_and_nothing_is_stored_or_restored()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            string test = Path.Combine(project, "tests", "LimitTests.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(test)!);
            File.WriteAllText(test, AcceptedTestText);
            var setup = HubPlan(project, ImplementationStep());
            Store.AddFrozenTests(setup.Id, new PlanFrozenTestSet(0, "dotnet test", [new PlanFrozenTestFile("tests/LimitTests.cs", Sha256Hex(AcceptedTestText))]));
            string written = "";
            var fake = CappedAgent(_ =>
            {
                // The step also names its code file, which the model changes: only the frozen test is in question here.
                Directory.CreateDirectory(Path.Combine(project, "src"));
                File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "class Limit { }\n");
                written = WorkspaceTools.WriteFileAsync(test, ChangedTestText, default).GetAwaiter().GetResult();
                return Task.FromResult("Done.");
            });
            string? seenAtCheck = null;
            await HubFrozenRunner(new WriterAgent(fake), command =>
            {
                if (command == "dotnet test") return TestsPassOutput;
                seenAtCheck ??= File.ReadAllText(test);
                return BuildPassOutput;
            }, enabled: false).RunPlanAsync(setup.Id, default).WaitAsync(HubFrozenTimeLimit);

            PlanRecord after = Store.Get(setup.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.StartsWith("Wrote", written, StringComparison.Ordinal);
            Assert.Equal(ChangedTestText, seenAtCheck);
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.FrozenTests);
            Assert.False(Directory.Exists(Path.Combine(PlansDirectory, setup.Id + ".frozen")));
        });
    }

    [Fact]
    public async Task With_the_setting_off_an_accepted_tests_step_stores_no_frozen_bytes()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            var setup = HubPlan(project, TestsStep());
            var fake = CappedAgent(_ => Task.FromResult(WriteAndReturn(project, "tests/LimitTests.cs", AcceptedTestText)));
            await HubFrozenRunner(new WriterAgent(fake), command => command == "dotnet test" ? TestsFailOutput : BuildPassOutput, enabled: false)
                .RunPlanAsync(setup.Id, default).WaitAsync(HubFrozenTimeLimit);

            Assert.False(Directory.Exists(Path.Combine(PlansDirectory, setup.Id + ".frozen")));
            Assert.Null(Store.Get(setup.Id)!.FrozenTests);
        });
    }
}
