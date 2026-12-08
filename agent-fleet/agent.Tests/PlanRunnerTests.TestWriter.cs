using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>
/// Who writes a tests step under each plan.testWriterNode choice: automatic (the default when unset), the step's own model, or a
/// named node, in Conservative and Aggressive hub mode. The run log names the writer and whether the choice was a setting or the default.
/// </summary>
public sealed partial class PlanRunnerTestsTestFirst
{
    [Theory]
    // Unset is automatic: in Conservative mode the hub is declined and the other heavy-tier node writes, on the heavy tier.
    [InlineData(null, false, "heavy", "auto (default)", "using the heavy tier")]
    // Automatic with the hub allowed (Aggressive mode and a recovery scope that allows the hub) uses the hub.
    [InlineData("auto", true, "hub", "auto (setting)", "hub writes the tests")]
    // The step's own model is the worker the workspace is on, whatever other nodes the fleet has.
    [InlineData("step", false, "worker-a", "step (setting)", "The step's own model writes the tests")]
    // A named node writes, without regard to the hub mode.
    [InlineData("writer", false, "writer", "writer (setting)", "writer writes the tests")]
    // A named hub is still declined in Conservative mode.
    [InlineData("hub", false, "heavy", "hub (setting)", "using the heavy tier")]
    public async Task Test_first_The_test_writer_setting_chooses_the_writer_and_the_run_log_says_why(string? setting, bool hubAllowed,
        string expectedMachine, string expectedChoice, string expectedReason)
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            if (hubAllowed) Store.Update(setup.Plan.Id, plan => plan with { RecoveryScope = PlanRecoveryScope.AllowHubRescue });
            FleetNodeConfig worker = new("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
                Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/key", "SHA256:synthetic-key", "/tmp/fleet-test", "linux"));
            FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true),
                worker, new FleetNodeConfig("writer", "http://writer.example.test/v1", "m", "writer", "standard"),
                new FleetNodeConfig("heavy", "http://heavy.example.test/v1", "m", "heavy", "heavy"));
            var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "fleet.config.json") }).Build();
            var mode = new FleetModeService(new FleetConfigStore(configuration));
            if (hubAllowed) mode.SetMode(FleetMode.Aggressive);
            var fake = WritesTestsOnly(project);
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover), options, health, () => TestsFailOutput,
                writer: setting, mode: mode).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(expectedMachine, Assert.Single(fake.Calls).Machine);
            PlanRunEvent started = Assert.Single(after.Events!, e => e.Kind == RunEventKind.AttemptStarted);
            Assert.Contains($"test writer {expectedChoice}", started.Detail);
            Assert.Contains(expectedReason, started.Detail);
            Assert.Contains(after.Events!, e => e.Kind == "harness-options" && e.Detail.EndsWith($"; test writer: {expectedChoice}", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task Test_first_Without_test_first_the_run_log_does_not_name_a_test_writer()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            await TestFirstRunner(new WriterAgent(WritesTestsOnly(project)), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => TestsPassOutput, enabled: false).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.DoesNotContain(after.Events!, e => e.Detail.Contains("test writer", StringComparison.Ordinal));
        });
    }
}
