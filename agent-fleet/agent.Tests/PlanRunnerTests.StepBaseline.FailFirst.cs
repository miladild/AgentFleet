using System.Text;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTests
{
    [Fact]
    public async Task Fail_first_after_a_restart_compares_the_new_tests_with_the_code_from_before_the_step()
    {
        string project = NewGitProject();
        try
        {
            var setup = WorkerPlan(project, CodeAndTestsStep() with { RetrySafe = true });
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                ScratchBehaviour = call => Task.FromResult(OldCodeInOverlay(call)
                    ? new FailFirstCheckResult(1, "Exit code: 1", 0.1)
                    : new FailFirstCheckResult(0, "Exit code: 0", 0.1))
            };
            using var cut = new CancellationTokenSource();
            int round = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                round++;
                if (round == 1)
                {
                    File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                    cut.Cancel();
                    return Task.FromResult("Wrote the code.");
                }

                Directory.CreateDirectory(Path.Combine(project, "tests"));
                File.WriteAllText(Path.Combine(project, "tests", "LimitTests.cs"), "tests\n");
                return Task.FromResult("Wrote the tests.");
            });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                WorkerRunner(agent, workspaces, setup.Options, setup.Health, FailFirstMode.Enforce).RunPlanAsync(setup.Plan.Id, cut.Token));

            await WorkerRunner(agent, workspaces, setup.Options, setup.Health, FailFirstMode.Enforce).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal("failed-before", OutcomeOf(Assert.Single(FailFirstEvents(after))));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }

    // The scratch check is given the project as the step started, with the code from before the step in the overlay.
    private static bool OldCodeInOverlay(FakeScratchCall call) =>
        call.Overlay.TryGetValue("src/limit.cs", out byte[]? code) && code is not null && Encoding.UTF8.GetString(code) == "old code\n";

    [Fact]
    public async Task Fail_first_after_a_re_approval_in_the_same_runner_compares_with_the_code_from_before_the_step()
    {
        string project = NewGitProject();
        try
        {
            var setup = WorkerPlan(project, CodeAndTestsStep() with { RetrySafe = true });
            var workspaces = new FakeWorkerWorkspaceManager(new WorkerWorkspaceRecoveryAnalysis([], [], []))
            {
                ScratchBehaviour = call => Task.FromResult(OldCodeInOverlay(call)
                    ? new FailFirstCheckResult(1, "Exit code: 1", 0.1)
                    : new FailFirstCheckResult(0, "Exit code: 0", 0.1))
            };
            PlanRunner? runner = null;
            int round = 0;
            var agent = new FakeStepAgent((_, _, _) =>
            {
                round++;
                if (round == 1)
                {
                    File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "new code\n");
                    runner!.Stop(setup.Plan.Id);
                    return Task.FromResult("Wrote the code.");
                }

                Directory.CreateDirectory(Path.Combine(project, "tests"));
                File.WriteAllText(Path.Combine(project, "tests", "LimitTests.cs"), "tests\n");
                return Task.FromResult("Wrote the tests.");
            });
            runner = WorkerRunner(agent, workspaces, setup.Options, setup.Health, FailFirstMode.Enforce);
            await runner.RunPlanAsync(setup.Plan.Id, default);
            Assert.Equal(PlanStatus.Blocked, Store.Get(setup.Plan.Id)!.Status);

            Store.Approve(setup.Plan.Id, autoRetries: 0);
            await runner.RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal("failed-before", OutcomeOf(Assert.Single(FailFirstEvents(after))));
        }
        finally
        {
            ScratchPaths.DeleteTree(project);
        }
    }
}
