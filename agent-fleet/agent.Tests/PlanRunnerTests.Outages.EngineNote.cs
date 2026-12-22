namespace AgentFleet.Tests;

/// <summary>
/// When a step waits out an infrastructure failure on a Junie Local machine, the run log says what the machine's engine last said about
/// its model, so a wait of tens of seconds reads as what it is: the model loading, or other requests being answered first. Any other
/// machine, and a model with nothing to explain the wait, leave the sentence as it was.
/// </summary>
public sealed class PlanRunnerTestsJunieOutages : PlanRunnerTestBase
{
    // Runs a step pinned to a machine whose engine reports the given status (null: no status, as a version without one answers); the
    // first attempt fails as if the model server had timed out. Returns the events of the wait.
    private async Task<IReadOnlyList<PlanRunEvent>> WaitOnMachineAsync(string? status, bool junie = true)
    {
        FleetNodeConfig hub = new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);
        FleetNodeConfig worker = junie
            ? new("worker-a", FakeJunieGateway.Address, FakeJunieGateway.Model, "worker", "standard", Api: "junie")
            : new("worker-a", "http://worker-a.example.test:11434/v1", "m", "worker", "standard");
        FleetOptions options = OptionsWithNodes(hub, worker);
        var health = new FleetHealthMonitor(options, junie ? TestHttpClientFactory.Shared(new FakeJunieGateway { Status = status }) : TestHttpClientFactory.Healthy());
        // The health check reads the engine's status before the step runs; the failure comes later.
        await health.GetNodeAsync("worker-a", forceProbe: true);

        PlanRecord plan = NewPlan(Step("write the file", tier: "standard"));
        plan = Store.SelectMachine(plan.Id, 1, "worker-a", out string? selectError)!;
        Assert.Null(selectError);
        plan = Store.Approve(plan.Id, recoveryScope: PlanRecoveryScope.WorkerOnly, autoRetries: 0)!;
        int calls = 0;
        var agent = new FakeStepAgent((_, _, _) => ++calls == 1
            ? throw new HttpRequestException("The request timed out.")
            : Task.FromResult("finished"));

        // A run that waits for a machine that never recovers must fail here, not hang.
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await new PlanRunnerBuilder(Store).WithAgent(agent).WithFleetOptions(options).WithHealthMonitor(health).WithoutDelays().Build()
            .RunPlanAsync(plan.Id, limit.Token);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        return [.. after.Events!.Where(runEvent => runEvent.Kind == RunEventKind.Waiting)];
    }

    [Fact]
    public async Task An_infrastructure_wait_on_a_loading_junie_machine_says_it_is_loading()
    {
        PlanRunEvent waiting = Assert.Single(await WaitOnMachineAsync(FakeJunieGateway.Loading));

        Assert.StartsWith("Infra failure on worker-a:", waiting.Detail, StringComparison.Ordinal);
        Assert.EndsWith("this does not count as an attempt. Junie Local says it is loading its model.", waiting.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_infrastructure_wait_on_a_busy_junie_machine_says_how_many_requests_run_and_wait()
    {
        PlanRunEvent waiting = Assert.Single(await WaitOnMachineAsync(FakeJunieGateway.Busy(waiting: 2)));

        Assert.EndsWith("this does not count as an attempt. Junie Local is answering another request (1 running, 2 waiting).", waiting.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("idle")]
    [InlineData("unloaded")]
    [InlineData("no status")]
    public async Task An_infrastructure_wait_on_a_junie_machine_with_nothing_to_say_is_worded_as_before(string engine)
    {
        string? status = engine switch
        {
            "idle" => FakeJunieGateway.Idle,
            "unloaded" => FakeJunieGateway.Unloaded,
            _ => null
        };

        PlanRunEvent waiting = Assert.Single(await WaitOnMachineAsync(status));

        Assert.EndsWith("before probing and retrying; this does not count as an attempt.", waiting.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_infrastructure_wait_on_another_kind_of_machine_is_worded_as_before()
    {
        PlanRunEvent waiting = Assert.Single(await WaitOnMachineAsync(FakeJunieGateway.Loading, junie: false));

        Assert.EndsWith("before probing and retrying; this does not count as an attempt.", waiting.Detail, StringComparison.Ordinal);
    }
}
