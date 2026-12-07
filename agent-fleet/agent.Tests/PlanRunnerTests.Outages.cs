namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsOutages : PlanRunnerTestBase
{
    [Fact]
    public async Task When_no_machine_answers_the_step_waits_without_spending_its_attempts()
    {
        PlanRecord plan = ApprovedPlan(Step("during a reboot", tier: "standard"));
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) => ++calls <= 12
            ? throw new HttpRequestException("No connection could be made because the target machine actively refused it.")
            : Task.FromResult("fine"));

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        // Twelve outages and then the first real attempt, still on the step's own tier: nothing was escalated.
        Assert.Equal(13, agent.Calls.Count);
        Assert.All(agent.Calls, call => Assert.Equal("standard", call.Tier));
        Assert.Equal(12, after.Events!.Count(e => e.Kind == RunEventKind.Waiting));
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Contains("does not count as an attempt", after.Events!.First(e => e.Kind == RunEventKind.Waiting).Detail);
    }

    [Fact]
    public async Task An_outage_keeps_waiting_past_the_former_eight_wait_limit()
    {
        PlanRecord plan = ApprovedPlan(Step("long reboot"));
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) => ++calls <= 20
            ? throw new HttpRequestException("unreachable")
            : Task.FromResult("fine"));

        await Runner(agent, Pass).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(21, agent.Calls.Count);
        Assert.Equal(20, after.Events!.Count(e => e.Kind == RunEventKind.Waiting));
        Assert.Equal(1, after.Steps[0].Attempts);
    }

    [Fact]
    public async Task Model_outage_uses_same_tier_alternate_then_hub_only_when_scope_allows()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetNodeConfig workerA = new("worker-a", "http://worker-a.example.test/v1", "m", "worker", "standard");
        FleetOptions workerOptions = OptionsWithNodes(
            hub,
            workerA,
            new FleetNodeConfig("worker-b", "http://worker-b.example.test/v1", "m", "worker", "standard"));
        var workerHealth = new FleetHealthMonitor(workerOptions, TestHttpClientFactory.Healthy());
        FleetOptions hubOptions = OptionsWithNodes(hub, workerA);
        var hubHealth = new FleetHealthMonitor(hubOptions, TestHttpClientFactory.Healthy());

        async Task<(string[] Machines, PlanRecord Plan)> RunPinnedAsync(FleetOptions options, FleetHealthMonitor health, bool allowHub)
        {
            PlanRecord plan = NewPlan(Step("recover", tier: "standard"));
            plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectError)!;
            Assert.Null(selectError);
            plan = Store.Approve(plan.Id, recoveryScope: allowHub ? PlanRecoveryScope.AllowHubRescue : PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
            int calls = 0;
            var agent = new FakeStepAgent((_, _, _) => ++calls == 1
                ? throw new HttpRequestException("model server unavailable")
                : Task.FromResult("finished"));
            var runner = new PlanRunnerBuilder(Store).WithAgent(agent).WithFleetOptions(options).WithHealthMonitor(health)
                .WithoutDelays().Build();

            await runner.RunPlanAsync(plan.Id, default);
            PlanRecord after = Store.Get(plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            return (agent.Calls.Select(call => call.Machine!).ToArray(), after);
        }

        (string[] sameTierMachines, PlanRecord sameTierPlan) = await RunPinnedAsync(workerOptions, workerHealth, allowHub: false);
        Assert.Equal(["worker-a", "worker-b"], sameTierMachines);
        Assert.Contains(sameTierPlan.Events!, runEvent => runEvent.Kind == RunEventKind.RecoveryRouted && runEvent.ModelNode == "worker-b");

        (string[] waitingMachines, PlanRecord waitingPlan) = await RunPinnedAsync(hubOptions, hubHealth, allowHub: false);
        Assert.Equal(["worker-a", "worker-a"], waitingMachines);
        Assert.Contains(waitingPlan.Events!, runEvent => runEvent.Kind == RunEventKind.InferenceProbePassed && runEvent.Node == "worker-a");

        (string[] hubMachines, PlanRecord hubPlan) = await RunPinnedAsync(hubOptions, hubHealth, allowHub: true);
        Assert.Equal(["worker-a", "hub"], hubMachines);
        Assert.Contains(hubPlan.Events!, runEvent => runEvent.Kind == RunEventKind.RecoveryRouted && runEvent.ModelNode == "hub");
    }

    [Fact]
    public async Task A_worker_ssh_transport_failure_waits_and_retries_on_the_same_worker_even_when_hub_rescue_is_allowed()
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetNodeConfig worker = new("worker-a", "http://worker.example.test/v1", "m", "worker", "standard");
        FleetOptions options = OptionsWithNodes(hub, worker);
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        PlanRecord plan = NewPlan(Step("recover worker connection", tier: "standard"));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectionError)!;
        Assert.Null(selectionError);
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.AllowHubRescue, autoRetries: 0)!;
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) => ++calls == 1
            ? throw new Renci.SshNet.Common.SshConnectionException("Client not connected.")
            : Task.FromResult("finished"));

        await new PlanRunnerBuilder(Store).WithAgent(agent).WithFleetOptions(options).WithHealthMonitor(health).WithoutDelays().Build()
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["worker-a", "worker-a"], agent.Calls.Select(call => call.Machine));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.Waiting &&
            runEvent.Detail.StartsWith("Infra failure on worker-a:", StringComparison.Ordinal));
        Assert.DoesNotContain(after.Events!, runEvent => runEvent.Kind == RunEventKind.RecoveryRouted && runEvent.ModelNode == "hub");
    }

    [Fact]
    public async Task An_outage_waits_only_until_the_plan_deadline()
    {
        PlanRecord plan = ApprovedPlan(Step("machines gone"));
        DateTimeOffset fakeNow = DateTimeOffset.UtcNow;
        DateTimeOffset deadline = fakeNow.AddSeconds(20);
        plan = Store.Update(plan.Id, current => current with { RunDeadlineUtc = deadline })!;
        var agent = new FakeStepAgent((_, _, _) => throw new HttpRequestException("unreachable"));
        int waits = 0;
        Task Delay(TimeSpan delay, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fakeNow = ++waits < 20 ? fakeNow + delay : deadline;
            return Task.CompletedTask;
        }

        await Runner(agent, Pass, transientDelay: _ => TimeSpan.FromSeconds(1), delayAsync: Delay, utcNow: () => fakeNow)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(20, agent.Calls.Count);
        Assert.Equal(20, after.Events!.Count(runEvent => runEvent.Kind == RunEventKind.Waiting));
        Assert.Contains(after.Events!, runEvent => runEvent.Kind == RunEventKind.RunDeadlineExceeded);
        Assert.Contains("deadline", after.Steps[0].Note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unknown_model_exceptions_wait_at_their_minimum_pacing_and_park_after_five()
    {
        PlanRecord plan = ApprovedPlan(Step("unknown errors"));
        var delays = new List<TimeSpan>();
        var agent = new FakeStepAgent((_, _, _) => throw new InvalidOperationException("unexpected model failure"));

        await Runner(agent, Pass, delayAsync: (delay, _) => { delays.Add(delay); return Task.CompletedTask; })
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(5, agent.Calls.Count);
        Assert.Equal([20d, 40d, 60d, 80d], delays.Select(delay => delay.TotalSeconds));
        Assert.Contains("InvalidOperationException", after.Steps[0].Note);
        Assert.Contains("five unknown failures", after.Steps[0].Note);
    }

    [Theory]
    [InlineData(typeof(HttpRequestException), true)]
    [InlineData(typeof(System.Net.Sockets.SocketException), true)]
    [InlineData(typeof(TimeoutException), true)]
    [InlineData(typeof(InvalidOperationException), false)]
    [InlineData(typeof(ArgumentException), false)]
    public void Outages_are_told_apart_from_other_failures(Type type, bool transient) =>
        Assert.Equal(transient, MachineAssignment.IsTransient((Exception)Activator.CreateInstance(type)!));

    [Fact]
    public void An_outage_wrapped_in_another_exception_is_still_an_outage() =>
        Assert.True(MachineAssignment.IsTransient(new InvalidOperationException("wrapper", new HttpRequestException("refused"))));
}
