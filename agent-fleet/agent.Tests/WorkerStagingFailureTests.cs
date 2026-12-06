using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>
/// Characterization of a step whose worker workspace cannot be staged or is unavailable: the step is parked as an
/// environment issue after one model round, nothing is checked or marked done, and a retry once the worker is healthy
/// again runs normally.
/// </summary>
public sealed class WorkerStagingFailureTests : PlanTestBase
{
    private const string WindowsPathFailure =
        @"Worker workspace unavailable: existing worker file C:\temp\alerts-test-1.json could not be read on the worker.";

    // A manager whose first staging calls throw the given exception and whose later ones hand out a healthy session.
    private sealed class FlakyStagingManager(Exception failure, int failures) : IWorkerWorkspaceManager
    {
        private readonly FakeWorkerWorkspaceManager _healthy = new(new WorkerWorkspaceRecoveryAnalysis([], [], []));
        private int _remaining = failures;

        public int StageCalls { get; private set; }

        public void Heal() => _remaining = 0;

        public Task<IWorkerWorkspaceSession> StageAsync(PlanRecord plan, PlanStep step, string machine, CancellationToken cancellationToken)
        {
            StageCalls++;
            if (_remaining > 0)
            {
                _remaining--;
                throw failure;
            }

            return _healthy.StageAsync(plan, step, machine, cancellationToken);
        }

        public Task<WorkerWorkspaceResume> ResumeInterruptedAsync(PlanRecord plan, PlanStep step, WorkerWorkspaceBaseline baseline,
            CancellationToken cancellationToken) => _healthy.ResumeInterruptedAsync(plan, step, baseline, cancellationToken);

        public Task<FailFirstCheckResult> RunScratchCheckAsync(ScratchCheckTarget target, IWorkerWorkspaceSession workspace,
            IReadOnlyDictionary<string, byte[]?> overlay, string command, CancellationToken cancellationToken) =>
            _healthy.RunScratchCheckAsync(target, workspace, overlay, command, cancellationToken);
    }

    private static async Task RunThenDeleteProjectAsync(string project, Func<Task> body)
    {
        try
        {
            await body();
        }
        finally
        {
            Directory.Delete(project, recursive: true);
        }
    }

    private (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health, string Project) NewWorkerPlan()
    {
        string project = ScratchPaths.Unique("fleet-staging-failure-");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "a.cs"), "class Sample { }\n");
        var worker = new FleetNodeConfig("worker-a", "http://worker.example.test/v1", "m", "worker", "standard",
            Workspace: new FleetWorkerWorkspaceConfig("worker.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(PlansDirectory, "fleet.config.json") })
            .Build();
        var configStore = new FleetConfigStore(configuration);
        configStore.Save(configStore.Current with { Nodes = [worker] });
        FleetOptions options = FleetOptions.Load(configuration, configStore);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = NewPlan(new PlanStepInput("stage worker", "detail", [], "dotnet build", "standard"));
        plan = Store.Update(plan.Id, current => current with { WorkingDirectory = project })!;
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        return (plan, options, health, project);
    }

    private PlanRunner RunnerFor(FakeStepAgent agent, Func<string, string> verify, IWorkerWorkspaceManager workspaces,
        (PlanRecord Plan, FleetOptions Options, FleetHealthMonitor Health, string Project) setup) =>
        new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(verify).WithTransientDelay(_ => TimeSpan.Zero)
            .WithFleetOptions(setup.Options).WithHealthMonitor(setup.Health).WithWorkers(workspaces)
            .WithDelayAsync((_, _) => Task.CompletedTask).Build();

    private static void AssertParkedAsEnvironmentIssue(PlanRecord after, string failureText)
    {
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        PlanRunEvent parked = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
        Assert.Equal("environment", parked.FailureSignature);
        Assert.Contains("could not be staged", parked.Detail, StringComparison.Ordinal);
        Assert.Contains(failureText, parked.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind is RunEventKind.StepDone or RunEventKind.CheckPassed);
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceFailed);
    }

    [Fact]
    public async Task A_workspace_that_cannot_be_staged_parks_the_step_as_an_environment_issue_without_checking_it()
    {
        var setup = NewWorkerPlan();
        await RunThenDeleteProjectAsync(setup.Project, async () =>
        {
            var workspaces = new FlakyStagingManager(new InvalidOperationException("Disk quota exceeded."), failures: 10);
            var agent = FakeStepAgent.Replying();
            int checks = 0;

            await RunnerFor(agent, command => { if (command == "dotnet build") checks++; return TestDoubles.Pass(command); }, workspaces, setup).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            AssertParkedAsEnvironmentIssue(after, "Disk quota exceeded.");
            Assert.Equal(1, workspaces.StageCalls);
            Assert.Empty(agent.Calls);
            Assert.Equal(0, checks);
        });
    }

    [Fact]
    public async Task A_workspace_failure_does_not_use_repair_rounds_or_automatic_retries()
    {
        var setup = NewWorkerPlan();
        await RunThenDeleteProjectAsync(setup.Project, async () =>
        {
            Store.Approve(setup.Plan.Id, autoRetries: 3);
            var workspaces = new FlakyStagingManager(new InvalidOperationException("Disk quota exceeded."), failures: 10);
            var agent = FakeStepAgent.Replying();

            await RunnerFor(agent, TestDoubles.Pass, workspaces, setup).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(1, workspaces.StageCalls);
            Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.WorkspaceFailed);
            Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
            Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepRetried);
            Assert.Equal(PlanStatus.Blocked, after.Status);
        });
    }

    [Fact]
    public async Task A_windows_style_path_in_the_workspace_failure_on_a_linux_worker_parks_the_step_the_same_way()
    {
        var setup = NewWorkerPlan();
        await RunThenDeleteProjectAsync(setup.Project, async () =>
        {
            var workspaces = new FlakyStagingManager(new InvalidOperationException(WindowsPathFailure), failures: 10);
            var agent = FakeStepAgent.Replying();
            int checks = 0;

            await RunnerFor(agent, command => { if (command == "dotnet build") checks++; return TestDoubles.Pass(command); }, workspaces, setup).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            AssertParkedAsEnvironmentIssue(after, @"existing worker file C:\temp\alerts-test-1.json");
            Assert.Equal(1, workspaces.StageCalls);
            Assert.Equal(0, checks);
        });
    }

    [Fact]
    public async Task A_workspace_failure_raised_during_the_model_call_parks_the_step_after_one_call()
    {
        var setup = NewWorkerPlan();
        await RunThenDeleteProjectAsync(setup.Project, async () =>
        {
            var workspaces = new FlakyStagingManager(new InvalidOperationException("unused"), failures: 0);
            var agent = new FakeStepAgent((_, _, _) => throw new InvalidOperationException(WindowsPathFailure));
            int checks = 0;

            await RunnerFor(agent, command => { if (command == "dotnet build") checks++; return TestDoubles.Pass(command); }, workspaces, setup).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            AssertParkedAsEnvironmentIssue(after, @"existing worker file C:\temp\alerts-test-1.json");
            Assert.Single(agent.Calls);
            Assert.Equal(0, checks);
        });
    }

    [Fact]
    public async Task A_step_parked_for_its_workspace_runs_normally_when_retried_after_the_worker_is_healthy()
    {
        var setup = NewWorkerPlan();
        await RunThenDeleteProjectAsync(setup.Project, async () =>
        {
            var workspaces = new FlakyStagingManager(new InvalidOperationException(WindowsPathFailure), failures: 10);
            var agent = FakeStepAgent.Replying();
            await RunnerFor(agent, TestDoubles.Pass, workspaces, setup).RunPlanAsync(setup.Plan.Id, default);
            Assert.Equal(StepStatus.Parked, Store.Get(setup.Plan.Id)!.Steps[0].Status);

            workspaces.Heal();
            Store.RetryStep(setup.Plan.Id, 1);
            Store.Approve(setup.Plan.Id, retryStopped: false, autoRetries: 0);
            await RunnerFor(agent, TestDoubles.Pass, workspaces, setup).RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            Assert.Equal(StepStatus.Done, after.Steps[0].Status);
            Assert.Single(agent.Calls);
            Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepDone);
        });
    }
}
