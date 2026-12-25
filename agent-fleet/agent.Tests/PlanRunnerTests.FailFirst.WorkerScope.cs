using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// The fail-first check while a real worker scope is current, as it is in a live run: the check runs inside the worker's scope,
// and the worker's copy has git metadata but no commit, so git there cannot describe the step's work. The step's changes are
// in the hub's copy once the round is synced, and the check must read them there.
public sealed partial class PlanRunnerTestsFailFirst
{
    private const string AlertsCode = "src/alerts.ts";
    private const string AlertsTest = "test/alerts.test.ts";

    // The model's round: a new module and a new test folder with its test, as a TypeScript project's step writes them.
    private static FakeStepAgent WritesAlertsModuleAndTest(string project) => new((_, _, _) =>
    {
        WriteProjectFile(project, AlertsCode, "export const alerts = [];\n");
        WriteProjectFile(project, AlertsTest, "import { alerts } from '../src/alerts';\n");
        return Task.FromResult("Done.");
    });

    // A real worker session, so entering the fake session makes the worker scope current the way the live runner does.
    private static WorkerWorkspaceSession RealWorkerScope() => new(new WorkerSessionSetup("worker-a",
        new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/worker-key.pem", "SHA256:synthetic-host-key",
            "/tmp/fleet-test/workspaces", "linux"),
        ScratchPaths.AnyExistingFolder, TimeSpan.FromSeconds(1)), NullLogger.Instance, fileAccess: new InMemoryWorkerFiles(),
        scope: new WorkerPlanScope([], null));

    // Git commands run for real in the hub project. Inside the worker scope they answer as the worker's copy does: its git
    // metadata has no commit, so HEAD cannot be read there.
    private PlanRunner WorkerScopedRunner(FakeStepAgent agent, FakeWorkerWorkspaceManager workspaces, FleetOptions options,
        FleetHealthMonitor health, FailFirstMode mode)
    {
        var tools = new PlanTools(Store, TestDoubles.Valid, (command, directory, cancellationToken) =>
        {
            if (!command.StartsWith("git ", StringComparison.Ordinal))
            {
                return Task.FromResult(Pass(command));
            }

            if (WorkerWorkspaceContext.Current is not null && command == "git rev-parse HEAD")
            {
                return Task.FromResult("Exit code: 128\n--- stdout ---\n\n--- stderr ---\nfatal: ambiguous argument 'HEAD': unknown revision");
            }

            return TestGit.RunShellAsync(command, directory, cancellationToken);
        });
        return new PlanRunnerBuilder(Store)
            .WithTools(tools)
            .WithAgent(agent)
            .OnWorker(options, health, workspaces)
            .WithoutDelays()
            .WithFailFirst(mode)
            .Build();
    }

    [Fact]
    public async Task A_round_that_writes_a_new_module_and_its_test_on_a_worker_is_checked_on_the_old_code()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, new PlanStepInput("Add the alerts module", "Store price alerts",
                [AlertsCode, AlertsTest], "npm test", "standard"));
            using WorkerWorkspaceSession scope = RealWorkerScope();
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover) { EnterScope = scope.Enter };

            await WorkerScopedRunner(WritesAlertsModuleAndTest(project), workspaces, setup.Options, setup.Health, FailFirstMode.Warn)
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            // Only its test uses the new module, so the step gets one more round, and each passing round is compared.
            Assert.Equal(["failed-before", "failed-before"], FailFirstEvents(after).Select(OutcomeOf));
            Assert.Contains(AlertsTest, FailFirstEvents(after).First().Detail, StringComparison.Ordinal);
            Assert.Equal(2, workspaces.ScratchCalls.Count);
            FakeScratchCall scratch = workspaces.ScratchCalls[0];
            Assert.Equal("npm test", scratch.Command);
            // The module did not exist before the step, so the old code is the project without it; the new test stays in place.
            Assert.True(scratch.Overlay.ContainsKey(AlertsCode));
            Assert.Null(scratch.Overlay[AlertsCode]);
            Assert.False(scratch.Overlay.ContainsKey(AlertsTest));
        });
    }

    [Fact]
    public async Task A_round_on_a_worker_whose_new_test_also_passes_on_the_old_code_is_sent_back_in_enforce()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, new PlanStepInput("Add the alerts module", "Store price alerts",
                [AlertsCode, AlertsTest], "npm test", "standard"));
            using WorkerWorkspaceSession scope = RealWorkerScope();
            int scratchChecks = 0;
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover)
            {
                EnterScope = scope.Enter,
                ScratchBehaviour = _ => Task.FromResult(++scratchChecks == 1
                    ? new FailFirstCheckResult(0, "Exit code: 0", 0.2)
                    : new FailFirstCheckResult(1, "Exit code: 1", 0.2))
            };
            FakeStepAgent agent = WritesAlertsModuleAndTest(project);

            await WorkerScopedRunner(agent, workspaces, setup.Options, setup.Health, FailFirstMode.Enforce).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(2, agent.Calls.Count);
            Assert.Contains(PassedBeforeFeedback, agent.Calls[1].Prompt, StringComparison.Ordinal);
            Assert.Equal(["passed-before", "failed-before"], FailFirstEvents(after).Select(OutcomeOf));
        });
    }
}
