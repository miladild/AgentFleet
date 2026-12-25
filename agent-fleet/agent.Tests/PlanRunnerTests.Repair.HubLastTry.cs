using System.Net;

namespace AgentFleet.Tests;

/// <summary>
/// The hub in Conservative mode: a fallback that writes a step once, for one attempt, after the workers have used up all their
/// tries. The run log keeps that the try was given, so it holds over a restart, and a retry by the user starts everything afresh.
/// </summary>
public sealed partial class PlanRunnerTestsRepair : PlanRunnerTestBase
{
    private static PlanRunEvent[] HubLastTriesOf(PlanRecord plan) =>
        [.. plan.Events!.Where(runEvent => runEvent.Kind == RunEventKind.StepRetried && runEvent.FailureClass == FleetPlanStore.HubLastTryClass)];

    private static string ParkedMessage(PlanRecord plan) =>
        Assert.Single(plan.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked).Detail;

    // A model that edits the file on every call; only the hub's edit is right, and only when hubFixes is set.
    private FakeStepAgent EditingAgent(bool hubFixes)
    {
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(SourceFile, hubFixes && agent.Calls[^1].Machine == "hub" ? "fixed" : $"try {agent.Calls.Count}");
            return Task.FromResult("Worked on it.");
        });
        return agent;
    }

    private string CheckWidget(string command) =>
        File.Exists(SourceFile) && File.ReadAllText(SourceFile) == "fixed" ? Pass(command) : FailWith("widget::renders");

    private static string[] Machines(string machine, int calls) => [.. Enumerable.Repeat(machine, calls)];

    // A fleet whose hub answers its health question with this status; the worker is healthy.
    private (FleetOptions Options, FleetHealthMonitor Health) FleetWithHubAnswering(HttpStatusCode status)
    {
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true),
            new FleetNodeConfig("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard"));
        return (options, new FleetHealthMonitor(options, TestHttpClientFactory.Healthy(refuse: request =>
            request.Method == HttpMethod.Post && request.RequestUri!.Host == "hub.example.test" ? status : null)));
    }

    [Fact]
    public async Task In_conservative_mode_the_hub_writes_a_step_only_after_every_try_of_the_workers()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = PlanWithRetries(1, PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = EditingAgent(hubFixes: true);

        await RepairRunner(agent, CheckWidget, options, health, roundsPerRung: 2, modeService: ModeService(FleetMode.Conservative))
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        // Two passes of two rungs with two rounds each, and only then the hub.
        Assert.Equal(8, agent.Calls.Count(call => call.Machine != "hub"));
        Assert.Equal("hub", agent.Calls[^1].Machine);
        Assert.Equal(9, agent.Calls.Count);
        Assert.Single(AutoRetriesOf(after));
        PlanRunEvent lastTry = Assert.Single(HubLastTriesOf(after));
        Assert.Equal("hub", lastTry.Node);
        Assert.Contains("takes one last try, because the workers have used up all their tries", lastTry.Detail, StringComparison.Ordinal);
        Assert.Contains("Hub mode is Conservative", lastTry.Detail, StringComparison.Ordinal);
        Assert.Contains("FAILED widget::renders", agent.Sessions[^1].Messages[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_hubs_last_try_is_one_attempt_with_the_rounds_of_one_rung_and_then_the_step_is_parked()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = EditingAgent(hubFixes: false);

        await RepairRunner(agent, CheckWidget, options, health, roundsPerRung: 2, modeService: ModeService(FleetMode.Conservative))
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Equal([.. Machines("worker-a", 4), .. Machines("hub", 2)], agent.Calls.Select(call => call.Machine));
        Assert.Equal(3, agent.Sessions.Count);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Single(HubLastTriesOf(after));
        Assert.Contains("The hub has had its one last try too.", ParkedMessage(after), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_worker_only_step_and_a_tests_step_never_get_the_hubs_last_try()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        FleetModeService mode = ModeService(FleetMode.Conservative);
        PlanRecord workerOnly = RepairPlan("worker-a", PlanRecoveryScope.WorkerOnly);
        PlanRecord tests = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        Store.Update(tests.Id, plan => plan.WithStep(1, step => step with { Kind = "tests" }));

        foreach (PlanRecord plan in new[] { workerOnly, tests })
        {
            FakeStepAgent agent = EditingAgent(hubFixes: true);
            await RepairRunner(agent, CheckWidget, options, health, roundsPerRung: 1, modeService: mode).RunPlanAsync(plan.Id, default);

            PlanRecord after = Store.Get(plan.Id)!;
            Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
            Assert.All(agent.Calls, call => Assert.Equal("worker-a", call.Machine));
            Assert.Empty(HubLastTriesOf(after));
        }

        Assert.Contains("recovery for this step is worker only", ParkedMessage(Store.Get(workerOnly.Id)!), StringComparison.Ordinal);
        Assert.Contains("switch Hub mode to Aggressive and retry this step", ParkedMessage(Store.Get(tests.Id)!), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Aggressive_mode_gives_no_extra_last_try()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = EditingAgent(hubFixes: false);

        await RepairRunner(agent, CheckWidget, options, health, roundsPerRung: 1, modeService: ModeService(FleetMode.Aggressive))
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Equal(["worker-a", "hub", "hub"], agent.Calls.Select(call => call.Machine));
        Assert.Empty(HubLastTriesOf(after));
    }

    [Fact]
    public async Task A_restart_in_the_hubs_last_try_goes_on_with_the_same_try_and_gives_no_second_one()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        FleetModeService mode = ModeService(FleetMode.Conservative);
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        Store.Update(plan.Id, current => current.WithStep(1, step => step with { RetrySafe = true }));
        using var backend = new CancellationTokenSource();
        FakeStepAgent before = null!;
        before = new FakeStepAgent((_, _, cancellationToken) =>
        {
            // The backend stops while the hub works on its second round.
            if (before.Calls.Count(call => call.Machine == "hub") == 2)
            {
                backend.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
            }

            File.WriteAllText(SourceFile, $"try {before.Calls.Count}");
            return Task.FromResult("Worked on it.");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RepairRunner(before, CheckWidget, options, health, roundsPerRung: 3, modeService: mode).RunPlanAsync(plan.Id, backend.Token));
        Assert.Equal(PlanStatus.Running, Store.Get(plan.Id)!.Status);

        FakeStepAgent resumed = EditingAgent(hubFixes: false);
        await RepairRunner(resumed, CheckWidget, options, health, roundsPerRung: 3, modeService: mode).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        // One of the three rounds was judged before the stop, so two are left.
        Assert.Equal(["hub", "hub"], resumed.Calls.Select(call => call.Machine));
        Assert.Single(HubLastTriesOf(after));
    }

    [Fact]
    public async Task A_retry_by_the_user_gives_the_workers_and_then_the_hub_fresh_tries()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        FleetModeService mode = ModeService(FleetMode.Conservative);
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        await RepairRunner(EditingAgent(hubFixes: false), CheckWidget, options, health, roundsPerRung: 1, modeService: mode).RunPlanAsync(plan.Id, default);
        Store.RetryStep(plan.Id, 1);
        Store.Approve(plan.Id);

        FakeStepAgent again = EditingAgent(hubFixes: true);
        await RepairRunner(again, CheckWidget, options, health, roundsPerRung: 1, modeService: mode).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["worker-a", "worker-a", "hub"], again.Calls.Select(call => call.Machine));
        Assert.Equal(2, HubLastTriesOf(after).Length);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "hub is not ready (inference_http_503)")]
    [InlineData(HttpStatusCode.Conflict, "the graphics card of hub is in use by another model")]
    public async Task A_hub_that_is_not_ready_for_its_last_try_parks_the_step_at_once(HttpStatusCode answer, string expected)
    {
        (FleetOptions options, FleetHealthMonitor health) = FleetWithHubAnswering(answer);
        await AssertParkedWithoutTheHub(options, health, expected);
    }

    [Fact]
    public async Task A_hub_whose_graphics_card_the_model_lab_uses_does_not_keep_the_step_waiting()
    {
        (FleetOptions options, _) = HubFleet();
        var guard = new GraphicsCardGuard(() => TestHttpClientFactory.Healthy().CreateClient("card"));
        using CardLease lab = guard.BlockForLabJob(new Uri("http://hub.example.test:11434"), "a model is being taught");
        await AssertParkedWithoutTheHub(options, new FleetHealthMonitor(options, TestHttpClientFactory.Healthy(), cardGuard: guard), "in use by the model lab");
    }

    private async Task AssertParkedWithoutTheHub(FleetOptions options, FleetHealthMonitor health, string expected)
    {
        PlanRecord plan = PlanWithRetries(0, PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = EditingAgent(hubFixes: true);

        await RepairRunner(agent, CheckWidget, options, health, roundsPerRung: 1, modeService: ModeService(FleetMode.Conservative))
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.DoesNotContain(agent.Calls, call => call.Machine == "hub");
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.Waiting);
        string message = ParkedMessage(after);
        Assert.Contains(expected, message, StringComparison.Ordinal);
        Assert.Contains("The step does not wait for the hub.", message, StringComparison.Ordinal);
        // What the workers left failing is still said.
        Assert.Contains("Still failing: widget::renders.", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_hub_call_that_fails_in_its_last_try_parks_the_step_without_a_wait_or_another_machine()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = RepairPlan("worker-a", PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((_, _, _) =>
        {
            if (agent.Calls[^1].Machine == "hub")
            {
                throw new HttpRequestException("The graphics card is in use.");
            }

            File.WriteAllText(SourceFile, $"try {agent.Calls.Count}");
            return Task.FromResult("Worked on it.");
        });

        await RepairRunner(agent, CheckWidget, options, health, roundsPerRung: 1, modeService: ModeService(FleetMode.Conservative))
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(["worker-a", "worker-a", "hub"], agent.Calls.Select(call => call.Machine));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.Waiting);
        PlanRunEvent parked = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked);
        Assert.Equal(ParkCause.HubUnavailable.Text, parked.FailureSignature);
        Assert.Contains("The graphics card is in use.", parked.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Steps_of_a_parallel_group_take_the_hubs_last_try_one_at_a_time()
    {
        FleetOptions options = OptionsWithNodes(new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true),
            new FleetNodeConfig("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard"),
            new FleetNodeConfig("worker-b", "http://worker-b.example.test/v1", "m", "worker", "light"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = Store.Approve(Store.Create(TestPlans.Draft("Group", "Two at once", ProjectDirectory,
        [
            new PlanStepInput("write one", "detail", ["one.txt"], "check one.txt", "light", ParallelGroup: "pair"),
            new PlanStepInput("write two", "detail", ["two.txt"], "check two.txt", "standard", ParallelGroup: "pair"),
            new PlanStepInput("validate everything", "detail", ["a.cs"], "check all", "standard")
        ])).Id, recoveryScope: PlanRecoveryScope.AllowHubRescue, autoRetries: 0, review: PlanSecondOpinion.Off)!;
        FakeStepAgent agent = null!;
        agent = new FakeStepAgent((prompt, _, _) =>
        {
            string? machine = agent.Calls.ToArray().Last(call => call.Prompt == prompt).Machine;
            string name = prompt.Contains("(1 of 3): write one", StringComparison.Ordinal) ? "one.txt" : prompt.Contains("(2 of 3): write two", StringComparison.Ordinal) ? "two.txt" : "a.cs";
            File.WriteAllText(Path.Combine(ProjectDirectory, name), machine == "hub" ? "fixed" : "partial " + Guid.NewGuid());
            return Task.FromResult("Wrote " + name);
        });

        await RepairRunner(agent, command =>
        {
            string file = Path.Combine(ProjectDirectory, command["check ".Length..]);
            return !command.EndsWith(".txt", StringComparison.Ordinal) || (File.Exists(file) && File.ReadAllText(file) == "fixed") ? Pass(command) : FailWith(command);
        }, options, health, roundsPerRung: 1, modeService: ModeService(FleetMode.Conservative)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.ParallelStarted);
        Assert.Equal([1, 2], HubLastTriesOf(after).Select(runEvent => runEvent.StepId!.Value).Order());
        Assert.Equal(2, agent.Calls.Count(call => call.Machine == "hub"));
    }
}
