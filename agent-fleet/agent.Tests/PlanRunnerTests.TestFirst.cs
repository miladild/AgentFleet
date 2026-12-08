using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsTestFirst : PlanRunnerTestBase
{
    [Fact]
    public async Task Test_first_Failing_tests_are_accepted_with_writer_role_guidance_and_one_decision()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var fake = WritesTestsOnly(project);
            var agent = new WriterAgent(fake);
            await TestFirstRunner(agent, workspaces, setup.Options, setup.Health, () => TestsFailOutput).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal([PlanRunnerToolPolicy.TestWriterRole], agent.Roles);
            Assert.Contains(PlanTestsStepPrompt.Addendum, Assert.Single(fake.Calls).Prompt);
            Assert.Equal("accepted", OutcomeOf(Assert.Single(after.Events!, e => e.Kind == RunEventKind.TestFirst)));
            Assert.DoesNotContain(after.Events!, e => e.Kind is RunEventKind.CheckAudit or RunEventKind.CheckHealed or RunEventKind.FailFirst or RunEventKind.StepReview);
            Assert.Contains(after.Events!, e => e.Kind == RunEventKind.CheckPassed && e.Detail.Contains("failed on the new tests as required"));
        });
    }

    [Theory]
    [InlineData(TestsPassOutput, "tests-pass", "these tests already pass")]
    [InlineData("Exit code: 1\nNo test is available in project", "no-test-ran", "no test ran: if the tests cannot import")]
    [InlineData("Exit code: 1\nerror CS1002: ; expected", "build-error", "build or syntax error")]
    [InlineData("Exit code: 1\nunknown output", "unreadable", "no test ran: if the tests cannot import")]
    public async Task Test_first_Rejected_checks_get_feedback_and_a_later_round_uses_the_same_rule(string firstOutput, string outcome, string feedback)
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            var fake = WritesTestsOnly(project);
            int checks = 0;
            await TestFirstRunner(new WriterAgent(fake), workspaces, setup.Options, setup.Health,
                () => ++checks <= 2 ? firstOutput : TestsFailOutput).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal([outcome, outcome, "accepted"], after.Events!.Where(e => e.Kind == RunEventKind.TestFirst).Select(OutcomeOf));
            Assert.Contains(feedback, fake.Calls[1].Prompt);
            Assert.Contains(feedback, fake.Calls[2].Prompt);
            Assert.DoesNotContain(after.Events!, e => e.Kind is RunEventKind.CheckAudit or RunEventKind.CheckHealed);
        });
    }

    [Fact]
    public async Task Test_first_An_implementation_edit_in_an_earlier_round_cannot_be_hidden_by_a_tests_only_later_round()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            int calls = 0;
            var fake = new FakeStepAgent((_, _, _) =>
            {
                if (++calls == 1) File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "changed implementation\n");
                Directory.CreateDirectory(Path.Combine(project, "tests"));
                File.WriteAllText(Path.Combine(project, "tests", "LimitTests.cs"), "tests round " + calls);
                return Task.FromResult("Done.");
            });
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => TestsFailOutput).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.NotEqual(StepStatus.Done, after.Steps[0].Status);
            Assert.True(fake.Calls.Count > 1);
            Assert.All(after.Events!.Where(e => e.Kind == RunEventKind.TestFirst), e => Assert.Equal("non-test-changed", OutcomeOf(e)));
            Assert.Contains("src/limit.cs", fake.Calls[1].Prompt);
        });
    }

    [Fact]
    public async Task Test_first_An_attempt_that_changes_no_file_is_never_accepted()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            var fake = FakeStepAgent.Replying();
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => TestsFailOutput).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.NotEqual(StepStatus.Done, after.Steps[0].Status);
            Assert.NotEmpty(fake.Calls);
            Assert.All(after.Events!.Where(e => e.Kind == RunEventKind.TestFirst), e => Assert.Equal("no-test-changes", OutcomeOf(e)));
            Assert.Contains("no test file was written or changed in this step", fake.Calls[1].Prompt);
        });
    }

    [Fact]
    public async Task Test_first_Off_treats_tests_kind_as_an_ordinary_step()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            var fake = WritesTestsOnly(project);
            var agent = new WriterAgent(fake);
            await TestFirstRunner(agent, new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => TestsPassOutput, enabled: false).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal([null], agent.Roles);
            Assert.DoesNotContain(PlanTestsStepPrompt.Addendum, Assert.Single(fake.Calls).Prompt);
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.TestFirst);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Test_first_Writer_route_is_separate_from_the_worker_and_hub_mode_is_respected(bool conservative)
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            FleetNodeConfig worker = new("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
                Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/key", "SHA256:synthetic-key", "/tmp/fleet-test", "linux"));
            FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true),
                worker, new FleetNodeConfig("writer", "http://writer.example.test/v1", "m", "writer", "standard"),
                new FleetNodeConfig("heavy", "http://heavy.example.test/v1", "m", "heavy", "heavy"));
            var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "fleet.config.json") }).Build();
            var mode = new FleetModeService(new FleetConfigStore(configuration));
            var fake = WritesTestsOnly(project);
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            await TestFirstRunner(new WriterAgent(fake), workspaces, options, health, () => TestsFailOutput,
                writer: conservative ? null : "writer", mode: mode).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(conservative ? "heavy" : "writer", Assert.Single(fake.Calls).Machine);
            Assert.Equal("worker-a", Assert.Single(workspaces.Sessions).Machine);
            if (conservative) Assert.Contains(after.Events!, e => e.Kind == RunEventKind.AttemptStarted && e.Detail.Contains("using the heavy tier"));
        });
    }

    [Fact]
    public async Task Test_first_A_tests_step_after_a_skeleton_is_written_by_its_own_worker_when_the_hub_is_declined_and_no_other_heavy_node_exists()
    {
        string project = NewGitProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            // The fleet of a hub and standard-tier workers only: in Conservative mode the hub may not write the tests, and there is
            // no other heavy-tier node to write them instead.
            var setup = WorkerPlan(project,
                new PlanStepInput("Add the limits skeleton", "Declare the limit functions", ["src/limit.cs"], "npx tsc --noEmit", "standard"),
                TestsStep());
            FleetNodeConfig worker = new("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
                Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/key", "SHA256:synthetic-key", "/tmp/fleet-test", "linux"));
            FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), worker);
            var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "fleet.config.json") }).Build();
            var mode = new FleetModeService(new FleetConfigStore(configuration));
            Assert.Equal(FleetMode.Conservative, mode.Mode);
            int calls = 0;
            var fake = new FakeStepAgent((_, _, _) =>
            {
                // The skeleton step (the first call) declares the code; the tests step writes tests that fail because the behaviour is missing.
                if (++calls == 1)
                    File.WriteAllText(Path.Combine(project, "src", "limit.cs"), "skeleton\n");
                else
                    WriteProjectFile(project, "tests/LimitTests.cs", "tests\n");
                return Task.FromResult("Done.");
            });
            var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
            await new PlanRunnerBuilder(Store).WithAgent(new WriterAgent(fake))
                .WithGitAwareChecks(command => command.Contains("tsc", StringComparison.Ordinal) ? TestDoubles.Pass(command) : TestsFailOutput)
                .OnWorker(options, health, workspaces).WithoutDelays()
                .WithRoundsPerRung(2).WithFailFirst(FailFirstMode.Warn).WithTestFirst(TestFirstMode.On)
                .WithTestWriterNode(() => null).WithModeService(mode).Build()
                .RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(2, fake.Calls.Count);
            Assert.Equal("worker-a", fake.Calls[1].Machine);
            Assert.Contains(after.Events!, e => e.StepId == 2 && e.Kind == RunEventKind.AttemptStarted && e.Detail.Contains("no other heavy-tier"));
            Assert.Equal("accepted", OutcomeOf(Assert.Single(after.Events!, e => e.Kind == RunEventKind.TestFirst)));
            Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.RoundClassified && e.StepId == 2 && e.FailureClass == "NoOp");
        });
    }

    [Fact]
    public async Task Test_first_Unknown_initial_change_baseline_is_never_accepted()
    {
        string project = NewFolderProject();
        await ScratchProject.RunAsync(project, async () =>
        {
            var setup = WorkerPlan(project, TestsStep());
            var fake = WritesTestsOnly(project);
            await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
                setup.Options, setup.Health, () => TestsFailOutput).RunPlanAsync(setup.Plan.Id, default);
            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.NotEqual(StepStatus.Done, after.Steps[0].Status);
            Assert.All(after.Events!.Where(e => e.Kind == RunEventKind.TestFirst), e => Assert.Equal("unreadable", OutcomeOf(e)));
        });
    }

    [Fact]
    public async Task Test_first_Interrupted_tests_step_waits_for_review_instead_of_using_ordinary_recovery_acceptance()
    {
        PlanRecord plan = InterruptedWorkerPlan(out _);
        Store.Update(plan.Id, current => current with { Steps = current.Steps.Select(s => s with { Kind = "tests" }).ToArray() });
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "worker", "standard"));
        var fake = FakeStepAgent.Replying();
        await TestFirstRunner(new WriterAgent(fake), new FakeWorkerWorkspaceManager(NothingToRecover),
            options, new FleetHealthMonitor(options, TestHttpClientFactory.Healthy()), () => TestsPassOutput).RunPlanAsync(plan.Id, default);
        Assert.NotEqual(StepStatus.Done, Store.Get(plan.Id)!.Steps[0].Status);
        Assert.Empty(fake.Calls);
    }
}
