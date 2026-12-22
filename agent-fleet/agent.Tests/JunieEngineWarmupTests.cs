using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// The model of a Junie Local machine is loaded when a plan's run starts, so the first step does not wait for it: which machines the
/// plan will use (the machine each open step's model runs on, which in conservative mode is never the hub), that the warm-up asks
/// only a machine whose model is unloaded, and that it never delays the run, never fails it and ends quietly with it.
/// </summary>
public sealed class JunieEngineWarmupTests : PlanRunnerTestBase
{
    private static FleetNodeConfig Worker(string name, string tier, string? api = "junie") =>
        new(name, $"http://{name}.example.test:{(api == "junie" ? 19239 : 11434)}/v1", api == "junie" ? FakeJunieGateway.Model : "m", "worker", tier,
            Api: api,
            Workspace: new FleetWorkerWorkspaceConfig($"{name}.example.test", "worker", "C:/fleet-test/worker-key.pem", "SHA256:synthetic-host-key",
                "/tmp/fleet-test/workspaces", "linux"));

    private static FleetNodeConfig OllamaHub => new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);

    private static FleetNodeConfig JunieHub => new("hub", "http://hub.example.test:19239/v1", FakeJunieGateway.Model, "hub", "heavy", Fallback: true, Api: "junie");

    private static HttpResponseMessage Ok() => TestDoubles.JsonReply(FakeJunieGateway.Completion);

    private static PlanRunnerServices Services(FleetOptions options, FleetHealthMonitor? health = null, FleetModeService? mode = null) =>
        new() { Fleet = options, Health = health, Mode = mode };

    private static FleetHealthMonitor HealthOf(FleetOptions options, FakeJunieGateway gateway) =>
        new(options, TestHttpClientFactory.Shared(gateway));

    private PlanRecord PlanWith(params (string Tier, string Status)[] steps)
    {
        PlanRecord plan = NewPlan([.. steps.Select(step => Step("step in " + step.Tier, tier: step.Tier))]);
        return Store.Update(plan.Id, current => current with
        {
            Steps = [.. current.Steps.Select((step, index) => step with { Status = steps[index].Status })]
        })!;
    }

    // ---- which machines the plan will use ----

    [Fact]
    public void Only_a_junie_machine_the_plans_open_steps_will_use_is_a_target()
    {
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"), Worker("quick", "light"), Worker("steady", "standard", "ollama"));

        IReadOnlyList<string> targets = EngineWarmup.TargetsOf(Services(options), PlanWith(("standard", StepStatus.Pending)));

        Assert.Equal(["fast"], targets);
    }

    [Fact]
    public void The_machines_of_every_tier_the_open_steps_name_are_targets()
    {
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"), Worker("quick", "light"), Worker("big", "heavy"));

        IReadOnlyList<string> targets = EngineWarmup.TargetsOf(Services(options), PlanWith(("standard", StepStatus.Pending), ("light", StepStatus.Pending)));

        Assert.Equal(["fast", "quick"], targets);
    }

    [Theory]
    [InlineData(StepStatus.Pending, true)]
    [InlineData(StepStatus.Running, true)]
    [InlineData(StepStatus.Failed, true)]
    [InlineData(StepStatus.Done, false)]
    [InlineData(StepStatus.Parked, false)]
    public void A_step_that_is_done_or_parked_does_not_make_its_machine_a_target(string status, bool target)
    {
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"));

        IReadOnlyList<string> targets = EngineWarmup.TargetsOf(Services(options), PlanWith(("standard", status)));

        string[] expected = target ? ["fast"] : [];
        Assert.Equal(expected, targets);
    }

    [Fact]
    public void A_machine_a_step_is_pinned_to_is_a_target_instead_of_the_one_of_its_tier()
    {
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"), Worker("quick", "light"));
        PlanRecord plan = PlanWith(("standard", StepStatus.Pending));
        plan = Store.SelectMachine(plan.Id, 1, "quick", out string? error)!;
        Assert.Null(error);

        IReadOnlyList<string> targets = EngineWarmup.TargetsOf(Services(options), plan);

        Assert.Equal(["quick"], targets);
    }

    [Fact]
    public void A_tier_with_no_worker_of_its_own_borrows_the_nearest_tiers_worker()
    {
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"), Worker("quick", "light"));

        IReadOnlyList<string> targets = EngineWarmup.TargetsOf(Services(options), PlanWith(("heavy", StepStatus.Pending)));

        Assert.Equal(["fast"], targets);
    }

    [Fact]
    public void The_hub_is_a_target_in_aggressive_mode_and_not_in_conservative_mode()
    {
        FleetOptions options = OptionsWithNodes(JunieHub, Worker("fast", "standard", "ollama"));
        PlanRecord plan = PlanWith(("standard", StepStatus.Pending));

        Assert.Equal(["hub"], EngineWarmup.TargetsOf(Services(options, mode: ModeService(FleetMode.Aggressive)), plan));
        Assert.Empty(EngineWarmup.TargetsOf(Services(options, mode: ModeService(FleetMode.Conservative)), plan));
        Assert.Empty(EngineWarmup.TargetsOf(Services(options), plan));
    }

    [Fact]
    public void A_plan_with_no_steps_to_run_has_no_targets()
    {
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"));

        Assert.Empty(EngineWarmup.TargetsOf(Services(options), PlanWith(("standard", StepStatus.Done))));
        Assert.Empty(EngineWarmup.TargetsOf(new PlanRunnerServices(), PlanWith(("standard", StepStatus.Pending))));
    }

    // ---- what the warm-up does ----

    [Fact]
    public async Task A_junie_machine_the_plan_does_not_use_is_not_warmed()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded };
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"), Worker("quick", "light"));

        await EngineWarmup.Begin(Services(options, HealthOf(options, gateway)), PlanWith(("standard", StepStatus.Pending)), NullLogger.Instance, CancellationToken.None);

        Assert.Equal(["fast.example.test"], gateway.QuestionHosts);
    }

    [Fact]
    public async Task Each_machine_the_plan_uses_is_warmed_once_and_only_when_its_model_is_unloaded()
    {
        var gateway = new FakeJunieGateway
        {
            StatusByHost = host => host == "fast.example.test" ? FakeJunieGateway.Unloaded : FakeJunieGateway.Idle
        };
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"), Worker("quick", "light"));

        await EngineWarmup.Begin(Services(options, HealthOf(options, gateway)),
            PlanWith(("standard", StepStatus.Pending), ("standard", StepStatus.Pending), ("light", StepStatus.Pending)), NullLogger.Instance, CancellationToken.None);

        Assert.Equal(["fast.example.test"], gateway.QuestionHosts);
    }

    [Fact]
    public async Task A_warm_up_that_fails_is_logged_as_a_warning_and_goes_no_further()
    {
        var gateway = new FakeJunieGateway
        {
            Status = FakeJunieGateway.Unloaded,
            OnChat = (_, _, _) => throw new InvalidOperationException("The gateway fell over.")
        };
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"));
        var log = new RecordingLogger();

        await EngineWarmup.Begin(Services(options, HealthOf(options, gateway)), PlanWith(("standard", StepStatus.Pending)), log, CancellationToken.None);

        string warning = Assert.Single(log.Warnings);
        Assert.Equal("Could not load the model of fast ahead of the plan's work.", warning);
    }

    [Fact]
    public async Task A_warm_up_ends_with_the_run_without_a_warning()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded };
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"));
        var log = new RecordingLogger();
        using var ended = new CancellationTokenSource();
        await ended.CancelAsync();

        await EngineWarmup.Begin(Services(options, HealthOf(options, gateway)), PlanWith(("standard", StepStatus.Pending)), log, ended.Token);

        Assert.Empty(log.Warnings);
        Assert.Empty(gateway.Questions);
    }

    [Fact]
    public async Task A_plan_runner_with_no_health_monitor_has_nothing_to_warm()
    {
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"));

        await EngineWarmup.Begin(Services(options), PlanWith(("standard", StepStatus.Pending)), NullLogger.Instance, CancellationToken.None);
    }

    [Fact]
    public async Task Starting_the_warm_up_does_not_wait_for_it()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new FakeJunieGateway
        {
            Status = FakeJunieGateway.Unloaded,
            OnChat = async (_, _, token) =>
            {
                asked.TrySetResult();
                await release.Task.WaitAsync(token);
                return Ok();
            }
        };
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"));

        EngineWarmup.Start(Services(options, HealthOf(options, gateway)), PlanWith(("standard", StepStatus.Pending)), NullLogger.Instance, CancellationToken.None);

        // Start has returned while the question is still waiting for the model: it did not wait for the answer.
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(release.Task.IsCompleted);
        release.SetResult();
    }

    // ---- the run ----

    private async Task<PlanRecord> RunAsync(FleetOptions options, FleetHealthMonitor health, ILogger? logger = null, FleetModeService? mode = null)
    {
        using ScratchFolder project = new("fleet-warm-up-");
        File.WriteAllText(Path.Combine(project, "a.cs"), "class Sample { }\n");
        PlanRecord plan = NewPlan(Step("build the feature", tier: "standard"));
        plan = Store.Update(plan.Id, current => current with { WorkingDirectory = project })!;
        plan = Store.Approve(plan.Id, autoRetries: 0)!;
        PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(FakeStepAgent.Replying()).WithChecks(Pass)
            .OnWorker(options, health, new FakeWorkerWorkspaceManager(NothingToRecover)).WithoutDelays()
            .WithModeService(mode).WithLogger(logger ?? NullLogger.Instance).Build();

        await runner.RunPlanAsync(plan.Id, default);

        return Store.Get(plan.Id)!;
    }

    [Fact]
    public async Task Starting_a_plan_run_warms_an_unloaded_junie_model_the_plan_uses()
    {
        var asked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new FakeJunieGateway
        {
            Status = FakeJunieGateway.Unloaded,
            OnChat = (_, request, _) =>
            {
                asked.TrySetResult(request.RequestUri!.Host);
                return Task.FromResult(Ok());
            }
        };
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"), Worker("quick", "light"));

        PlanRecord after = await RunAsync(options, HealthOf(options, gateway));

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("fast.example.test", await asked.Task.WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.DoesNotContain("quick.example.test", gateway.QuestionHosts);
    }

    [Fact]
    public async Task A_warm_up_that_fails_does_not_fail_the_run()
    {
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new FakeJunieGateway
        {
            Status = FakeJunieGateway.Unloaded,
            OnChat = (_, _, _) =>
            {
                asked.TrySetResult();
                throw new InvalidOperationException("The gateway fell over.");
            }
        };
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard"));

        PlanRecord after = await RunAsync(options, HealthOf(options, gateway));

        Assert.Equal(PlanStatus.Done, after.Status);
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_run_that_uses_no_junie_machine_asks_nothing_of_one()
    {
        var hosts = new List<string>();
        FleetOptions options = OptionsWithNodes(OllamaHub, Worker("fast", "standard", "ollama"), Worker("quick", "light"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy(refuse: request =>
        {
            lock (hosts)
            {
                hosts.Add(request.RequestUri!.Host);
            }

            return null;
        }));

        PlanRecord after = await RunAsync(options, health);

        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.DoesNotContain("quick.example.test", hosts);
    }
}
