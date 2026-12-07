using System.Text;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsHubFrozen : PlanRunnerTestBase
{
    [Fact]
    public async Task On_the_hub_a_frozen_test_that_a_command_changed_is_put_back_before_the_check_and_the_next_round_names_it()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            string test = Path.Combine(project, "tests", "LimitTests.cs");
            var setup = HubPlan(project, TestsStep(), ImplementationStep());
            var seenAtCheck = new List<string>();
            var scopeAtCheck = new List<bool>();
            int testRuns = 0, buildRuns = 0;
            var fake = CappedAgent(call => Task.FromResult(call switch
            {
                0 => WriteAndReturn(project, "tests/LimitTests.cs", AcceptedTestText),
                1 => WriteAndReturn(test, ChangedTestText),
                _ => "Done.",
            }));
            var runner = HubFrozenRunner(new WriterAgent(fake), command =>
            {
                if (command == "dotnet test") return ++testRuns == 1 ? TestsFailOutput : TestsPassOutput;
                seenAtCheck.Add(File.ReadAllText(test));
                scopeAtCheck.Add(HubFrozenTestScope.Current is not null);
                return ++buildRuns == 1 ? BuildFailOutput : BuildPassOutput;
            });

            await runner.RunPlanAsync(setup.Id, default).WaitAsync(HubFrozenTimeLimit);

            PlanRecord after = Store.Get(setup.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(AcceptedTestText, seenAtCheck[0]);
            Assert.DoesNotContain(true, scopeAtCheck);
            Assert.Null(HubFrozenTestScope.Current);
            Assert.Contains("These fixed test files were changed and have been put back; change the code, not the tests: tests/LimitTests.cs",
                fake.Calls[2].Prompt);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.FrozenTests && e.Detail.Contains("tests/LimitTests.cs"));
        });
    }

    [Fact]
    public async Task On_the_hub_the_implementation_proof_runs_against_the_restored_frozen_test()
    {
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            string test = Path.Combine(project, "tests", "LimitTests.cs");
            var setup = HubPlan(project, TestsStep(), ImplementationStep());
            var testsSeenByProof = new List<string>();
            int testRuns = 0;
            var fake = CappedAgent(call => Task.FromResult(call == 0 ? WriteAndReturn(project, "tests/LimitTests.cs", AcceptedTestText) : "Done."));
            var runner = HubFrozenRunner(new WriterAgent(fake), command =>
            {
                if (command == "dotnet test")
                {
                    if (++testRuns == 1) return TestsFailOutput;
                    testsSeenByProof.Add(File.ReadAllText(test));
                    return TestsPassOutput;
                }

                // A command that the check runs changes the frozen test after the check has looked at it.
                File.WriteAllText(test, ChangedTestText);
                return BuildPassOutput;
            });

            await runner.RunPlanAsync(setup.Id, default).WaitAsync(HubFrozenTimeLimit);

            PlanRecord after = Store.Get(setup.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(AcceptedTestText, Assert.Single(testsSeenByProof));
        });
    }

    [Fact]
    public async Task On_the_hub_a_frozen_test_deleted_by_a_command_comes_back_before_the_check()
    {
        // The accepted test is committed and named by the step, so neither the git restore of deleted files nor the snapshot
        // of the attempt's own work brings it back: only the frozen restore can.
        string project = NewGitProject();
        await RunThenDeleteTreeAsync(project, async () =>
        {
            string test = Path.Combine(project, "tests", "LimitTests.cs");
            WriteProjectFile(project, "tests/LimitTests.cs", AcceptedTestText);
            TestGit.Run(project, "add", "-A");
            TestGit.Run(project, "commit", "-qm", "accepted test");
            var setup = HubPlan(project, new PlanStepInput("Implement limits", "Reject zero", ["src/limit.cs", "tests/LimitTests.cs"], "dotnet build", "standard"));
            Store.AddFrozenTests(setup.Id, new PlanFrozenTestSet(0, "dotnet test", [new PlanFrozenTestFile("tests/LimitTests.cs", Sha256Hex(AcceptedTestText))]));
            Store.SaveFrozenContent(setup.Id, Encoding.UTF8.GetBytes(AcceptedTestText));
            var seenAtCheck = new List<string>();
            var fake = CappedAgent(call =>
            {
                if (call != 0) return Task.FromResult("Done.");
                WriteProjectFile(project, "src/limit.cs", "code\n");
                return Task.FromResult(DeleteAndReturn(test));
            });
            await HubFrozenRunner(new WriterAgent(fake), command =>
            {
                if (command == "dotnet test") return TestsPassOutput;
                seenAtCheck.Add(File.Exists(test) ? File.ReadAllText(test) : "missing");
                return BuildPassOutput;
            }).RunPlanAsync(setup.Id, default).WaitAsync(HubFrozenTimeLimit);

            // The step names the test but the restored test is unchanged, so the step is not accepted; what this test shows is what
            // the check saw, and that the restore was recorded.
            PlanRecord after = Store.Get(setup.Id)!;
            Assert.NotEmpty(seenAtCheck);
            Assert.All(seenAtCheck, seen => Assert.Equal(AcceptedTestText, seen));
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.FrozenTests && e.Detail.Contains("\"restored\":1"));
        });
    }
}
