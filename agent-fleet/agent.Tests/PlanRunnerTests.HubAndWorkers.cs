using System.Net;

namespace AgentFleet.Tests;

/// <summary>
/// A hub without a workspace and two workers of different tiers on one plan, in Conservative mode: who writes a heavy step when
/// plan.heavyStepsOnHub is on, and whose model a step borrows when its own has been gone for longer than limits.modelWaitMinutes.
/// </summary>
public sealed class PlanRunnerTestsHubAndWorkers : PlanRunnerTestBase
{
    // The hub's name is not "hub", so that only its role keeps it out of the choices of workers.
    private const string HubName = "big";
    private const string Standard = "standard-worker";
    private const string Light = "light-worker";

    // The machines whose model is gone: they refuse every probe and every call.
    private readonly HashSet<string> _gone = [];
    private DateTimeOffset _now = DateTimeOffset.UtcNow;
    private TimeSpan _waited;
    private Action? _onWait;

    private static FleetNodeConfig Worker(string name, string tier) =>
        new(name, $"http://{name}.example.test/v1", "m", "worker", tier,
            Workspace: new FleetWorkerWorkspaceConfig($"{name}.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));

    private sealed record Setup(string Tier = "heavy", string Scope = PlanRecoveryScope.AllowHubRescue, bool HeavyStepsOnHub = false,
        string? Pinned = null, string? Kind = null, string Review = PlanSecondOpinion.Off, bool LabUsesHub = false,
        int? ModelWaitMinutes = null);

    private sealed record Outcome(PlanRecord Plan, string[] Asked, List<string> Staged, string?[] Reviewers)
    {
        public PlanRunEvent[] EventsOf(string kind) => [.. Plan.Events!.Where(runEvent => runEvent.Kind == kind)];
    }

    // Runs one step. A call to a machine whose model is gone fails; before may change which ones are gone. Waits pass at once on a
    // clock of their own.
    private async Task<Outcome> RunAsync(Setup setup, Action<string>? before = null, Func<string, string>? check = null)
    {
        File.WriteAllText(SourceFile, "class Sample { }");
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig(HubName, "http://big.example.test/v1", "m", "hub", "heavy", Fallback: true),
            Worker(Standard, "standard"), Worker(Light, "light"));
        var guard = new GraphicsCardGuard(() => TestHttpClientFactory.Healthy().CreateClient("card"));
        using CardLease? lab = setup.LabUsesHub ? guard.BlockForLabJob(new Uri("http://big.example.test:11434"), "a model is being taught") : null;
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy(refuse: request =>
            _gone.Any(name => request.RequestUri!.Host == name + ".example.test") ? HttpStatusCode.ServiceUnavailable : null), cardGuard: guard);

        PlanRecord plan = Store.Create(TestPlans.Draft("Together", "goal", ProjectDirectory,
            [new PlanStepInput("build the feature", "detail", ["a.cs"], "check", setup.Tier, Kind: setup.Kind)]));
        if (setup.Pinned is { } machine)
        {
            Assert.NotNull(Store.SelectMachine(plan.Id, 1, machine, out _));
        }

        Store.Approve(plan.Id, recoveryScope: setup.Scope, autoRetries: 0, review: setup.Review);
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            string asked = agent.Calls[^1].Machine!;
            before?.Invoke(asked);
            return _gone.Contains(asked) ? throw new HttpRequestException("model server unavailable") : Task.FromResult("Done.");
        });
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
        // A step that waits for ever must fail here, not hang.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await new PlanRunnerBuilder(Store).WithAgent(agent).WithChecks(check ?? Pass).OnWorker(options, health, workspaces)
            .WithModeService(ModeService(FleetMode.Conservative)).WithHeavyStepsOnHub(setup.HeavyStepsOnHub)
            .WithLimits(() => PlanLimits.Resolve(new FleetLimitsConfig(RoundsPerStage: 1, ModelWaitMinutes: setup.ModelWaitMinutes), FleetSettings.Defaults))
            .WithTransientDelay(wait => TimeSpan.FromMinutes(Math.Min(wait + 1, 15))).WithUtcNow(() => _now)
            .WithDelayAsync((delay, cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                _now += delay;
                _waited += delay;
                _onWait?.Invoke();
                return Task.CompletedTask;
            }).Build().RunPlanAsync(plan.Id, limit.Token);
        return new Outcome(Store.Get(plan.Id)!, [.. agent.Calls.Select(call => call.Machine!)], workspaces.StagedMachines,
            [.. agent.Audits.Select(audit => audit.Machine)]);
    }

    [Fact]
    public async Task Conservative_heavy_step_is_written_by_the_hub_with_a_worker_workspace()
    {
        Outcome run = await RunAsync(new Setup(HeavyStepsOnHub: true));

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        Assert.Equal([HubName], run.Asked);
        Assert.Equal([Standard], run.Staged);
        PlanRunEvent chosen = Assert.Single(run.EventsOf(RunEventKind.MachineSelected), runEvent => runEvent.ModelNode == HubName);
        Assert.Contains("plan.heavyStepsOnHub is on", chosen.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_worker_reviews_the_heavy_step_the_hub_wrote()
    {
        Outcome run = await RunAsync(new Setup(HeavyStepsOnHub: true, Review: PlanSecondOpinion.Auto));

        Assert.Equal([HubName], run.Asked);
        // The fake answers no question about the code, so the same reviewer is asked once more.
        Assert.Equal([Standard], run.Reviewers.Distinct());
    }

    [Fact]
    public async Task The_setting_off_keeps_todays_choice()
    {
        Outcome run = await RunAsync(new Setup());

        Assert.Equal([Standard], run.Asked);
        Assert.Equal([Standard], run.Staged);
    }

    [Theory]
    [InlineData("standard", Standard)]
    [InlineData("light", Light)]
    public async Task Standard_steps_stay_off_the_hub(string tier, string worker)
    {
        Outcome run = await RunAsync(new Setup(tier, HeavyStepsOnHub: true));

        Assert.Equal([worker], run.Asked);
    }

    [Fact]
    public async Task A_worker_only_heavy_step_stays_on_the_worker()
    {
        Outcome run = await RunAsync(new Setup(Scope: PlanRecoveryScope.WorkerOnly, HeavyStepsOnHub: true));

        Assert.Equal([Standard], run.Asked);
    }

    [Fact]
    public async Task A_heavy_tests_step_and_a_pinned_heavy_step_stay_on_the_worker()
    {
        Assert.Equal([Standard], (await RunAsync(new Setup(Kind: "tests", HeavyStepsOnHub: true))).Asked);
        Assert.Equal([Standard], (await RunAsync(new Setup(Pinned: Standard, HeavyStepsOnHub: true))).Asked);
    }

    [Theory]
    [InlineData(false, "big is not ready")]
    [InlineData(true, "in use by the model lab")]
    public async Task A_hub_that_is_not_ready_leaves_the_step_with_the_worker(bool labUsesHub, string why)
    {
        if (!labUsesHub) _gone.Add(HubName);
        Outcome run = await RunAsync(new Setup(HeavyStepsOnHub: true, LabUsesHub: labUsesHub));

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        Assert.Equal([Standard], run.Asked);
        Assert.Single(run.EventsOf(RunEventKind.MachineSelected), runEvent => runEvent.Detail.Contains(why, StringComparison.Ordinal));
        Assert.Empty(run.EventsOf(RunEventKind.Waiting));
    }

    [Fact]
    public async Task A_hub_that_fails_while_it_writes_a_heavy_step_hands_it_to_the_worker_at_once()
    {
        Outcome run = await RunAsync(new Setup(HeavyStepsOnHub: true), before: _ => _gone.Add(HubName));

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        Assert.Equal([HubName, Standard], run.Asked);
        Assert.Empty(run.EventsOf(RunEventKind.Waiting));
        Assert.Contains("goes on with its worker's model", Assert.Single(run.EventsOf(RunEventKind.RecoveryRouted)).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_hub_keeps_a_heavy_step_on_every_rung_and_gets_no_last_try_after_it()
    {
        Outcome run = await RunAsync(new Setup(HeavyStepsOnHub: true), check: _ => FailWith("widget::renders"));

        Assert.Equal(StepStatus.Parked, run.Plan.Steps[0].Status);
        Assert.Equal([HubName, HubName], run.Asked);
        Assert.DoesNotContain(run.EventsOf(RunEventKind.RungChanged), runEvent => runEvent.Detail.Contains("one last try", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData(3, 3)]
    public async Task A_model_outage_longer_than_the_limit_borrows_another_model(int? limit, int minutes)
    {
        Outcome run = await RunAsync(new Setup("standard", ModelWaitMinutes: limit), before: _ => _gone.Add(Standard));

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        Assert.Equal([Standard, HubName], run.Asked);
        Assert.Equal([Standard, Standard], run.Staged);
        Assert.Equal(TimeSpan.FromMinutes(minutes), _waited);
        PlanRunEvent borrowed = Assert.Single(run.EventsOf(RunEventKind.RecoveryRouted));
        Assert.Equal((HubName, Standard), (borrowed.ModelNode, borrowed.WorkspaceNode));
        Assert.Contains($"has been gone for {minutes} minutes", borrowed.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_step_whose_worker_was_never_ready_borrows_a_model_and_keeps_its_own_worker_for_its_files()
    {
        _gone.Add(Standard);
        Outcome run = await RunAsync(new Setup("standard"));

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        Assert.Equal([HubName], run.Asked);
        Assert.Equal([Standard], run.Staged);
        Assert.Equal(TimeSpan.FromMinutes(10), _waited);
        Assert.Single(run.EventsOf(RunEventKind.RecoveryRouted));
    }

    [Theory]
    [InlineData("standard")]
    [InlineData("heavy")]
    public async Task A_worker_only_step_never_borrows_the_hub(string tier)
    {
        Outcome run = await RunAsync(new Setup(tier, PlanRecoveryScope.WorkerOnly), before: _ => _gone.Add(Standard));

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        Assert.Equal([Standard, Light], run.Asked);
        Assert.Equal([Standard, Standard], run.Staged);
    }

    [Fact]
    public async Task The_hub_last_try_is_spent_once()
    {
        string writer = string.Empty;
        Outcome run = await RunAsync(new Setup("standard"), before: asked => { writer = asked; _gone.Add(Standard); },
            check: command => writer == HubName ? FailWith("widget::renders") : Pass(command));

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        // The hub's round fails its check, so the next conversation is the worker's again, and then another worker is borrowed.
        Assert.Equal([Standard, HubName, Standard, Light], run.Asked);
        Assert.Equal(2, run.EventsOf(RunEventKind.RecoveryRouted).Length);
    }

    [Fact]
    public async Task A_pinned_step_keeps_waiting()
    {
        _onWait = () => { if (_waited > TimeSpan.FromMinutes(30)) _gone.Clear(); };
        Outcome run = await RunAsync(new Setup("standard", Pinned: Standard), before: _ => { if (_waited == TimeSpan.Zero) _gone.Add(Standard); });

        Assert.Equal(PlanStatus.Done, run.Plan.Status);
        Assert.Equal([Standard, Standard], run.Asked);
        Assert.True(_waited > TimeSpan.FromMinutes(30));
        Assert.Empty(run.EventsOf(RunEventKind.RecoveryRouted));
    }

    [Fact]
    public async Task A_step_that_can_borrow_no_model_waits_until_the_run_deadline()
    {
        _gone.UnionWith([HubName, Light]);
        Outcome run = await RunAsync(new Setup("standard"), before: _ => _gone.Add(Standard));

        Assert.Equal(PlanStatus.Blocked, run.Plan.Status);
        Assert.Equal([Standard], run.Asked);
        Assert.Single(run.EventsOf(RunEventKind.RunDeadlineExceeded));
        Assert.Empty(run.EventsOf(RunEventKind.RecoveryRouted));
    }
}
