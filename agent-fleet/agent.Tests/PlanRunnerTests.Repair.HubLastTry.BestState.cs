namespace AgentFleet.Tests;

/// <summary>What the hub's one last try leaves behind when it does not finish the step, and where it works when the workers have workspaces.</summary>
public sealed partial class PlanRunnerTestsRepair : PlanRunnerTestBase
{
    private const string MissingNode = "Exit code: 127\n--- stderr ---\nsh: node: command not found";

    // The workers leave two tests failing when nothing else is given; what the hub writes is given, and its call fails after it when callFails is set.
    private async Task<PlanRecord> RunWithHubWriting(string[] hubWrites, bool callFails = false, int roundsPerRung = 1, string workersWrite = "one")
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        int hubCalls = 0;
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            bool onHub = agent.Calls[^1].Machine == "hub";
            File.WriteAllText(SourceFile, onHub ? hubWrites[Math.Min(hubCalls++, hubWrites.Length - 1)] : workersWrite);
            return onHub && callFails ? throw new HttpRequestException("The connection was lost.") : Task.FromResult("Worked on it.");
        });

        await RepairRunner(agent, _ => ChecksOf(File.ReadAllText(SourceFile)), options, health, roundsPerRung,
            modeService: ModeService(FleetMode.Conservative)).RunPlanAsync(plan.Id, default);
        return Store.Get(plan.Id)!;
    }

    [Fact]
    public async Task A_last_try_that_leaves_more_failing_than_the_workers_did_is_undone()
    {
        PlanRecord after = await RunWithHubWriting(["broke it"]);

        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Equal("one", File.ReadAllText(SourceFile));
        PlanRunEvent undone = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundRolledBack);
        Assert.Contains("4 failing", undone.Detail, StringComparison.Ordinal);
        Assert.Contains("had 2 failing", undone.Detail, StringComparison.Ordinal);
        Assert.Contains("Failing at the end of every pass: t1; t2.", ParkedMessage(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_last_try_that_gets_closer_is_kept()
    {
        PlanRecord after = await RunWithHubWriting(["two again", "two"], roundsPerRung: 2);

        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Equal("two", File.ReadAllText(SourceFile));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundRolledBack);
    }

    [Fact]
    public async Task A_last_try_that_runs_the_tests_is_kept_after_workers_whose_tests_did_not_load()
    {
        PlanRecord after = await RunWithHubWriting(["broke it"], workersWrite: "broke the suite");

        Assert.Equal("broke it", File.ReadAllText(SourceFile));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RoundRolledBack);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task What_the_hub_wrote_before_its_call_failed_is_undone(int roundsPerRung)
    {
        PlanRecord after = await RunWithHubWriting(["half a file"], callFails: true, roundsPerRung);

        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Equal("one", File.ReadAllText(SourceFile));
        Assert.Contains("Still failing: t1; t2.", ParkedMessage(after), StringComparison.Ordinal);
    }

    // The hub runs one model on an engine and has no workspace; the workers have one each.
    private static FleetNodeConfig EngineHub => new("hub", "http://hub.example.test:19239/v1", FakeJunieGateway.Model, "hub", "heavy", Fallback: true, Api: "junie");

    private static FleetNodeConfig EngineWorker(string name) =>
        new(name, $"http://{name}.example.test:8000/v1", FakeJunieGateway.Model, "worker", "standard", Api: "strata",
            Workspace: new FleetWorkerWorkspaceConfig($"{name}.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));

    private async Task<(PlanRecord Plan, FakeStepAgent Agent, FakeWorkerWorkspaceManager Workspaces)> RunOnWorkspaces(
        Func<string, string> checkOn, params string[] workers)
    {
        FleetOptions options = OptionsWithNodes([EngineHub, .. workers.Select(EngineWorker)]);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Shared(new FakeJunieGateway { Status = FakeJunieGateway.Unloaded }));
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
        PlanRecord plan = PlanWithRetries(0, PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = EditingAgent(hubFixes: true);
        PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(agent)
            .WithTools(RepairTools(command => command == "dotnet build" ? checkOn(workspaces.StagedMachines[^1]) : Pass(command)))
            .OnWorker(options, health, workspaces).WithoutDelays().WithRoundsPerRung(1)
            .WithModeService(ModeService(FleetMode.Conservative)).Build();
        await runner.RunPlanAsync(plan.Id, default);
        return (Store.Get(plan.Id)!, agent, workspaces);
    }

    [Fact]
    public async Task A_hub_without_a_workspace_works_and_is_checked_in_the_workers_workspace()
    {
        (PlanRecord after, FakeStepAgent agent, FakeWorkerWorkspaceManager workspaces) = await RunOnWorkspaces(_ => CheckWidget("check"), "worker-a");

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["worker-a", "worker-a", "hub"], agent.Calls.Select(call => call.Machine));
        Assert.Equal(Machines("worker-a", 3), workspaces.StagedMachines);
    }

    [Fact]
    public async Task A_last_try_on_a_worker_that_cannot_run_the_check_goes_on_at_the_next_worker()
    {
        (PlanRecord after, FakeStepAgent agent, _) = await RunOnWorkspaces(
            machine => machine == "worker-b" ? MissingNode : CheckWidget("check"), "worker-a", "worker-b");

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("hub", agent.Calls[^1].Machine);
        Assert.Single(HubLastTriesOf(after));
    }
}
