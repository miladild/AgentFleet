namespace AgentFleet.Tests;

/// <summary>
/// A spent repair ladder is started over only when another pass could go differently. A pass that would repeat the last one is not
/// run: the step is parked at once, with a message that says what was tried and what is left to do.
/// </summary>
public sealed partial class PlanRunnerTestsRepair : PlanRunnerTestBase
{
    [Fact]
    public async Task A_step_whose_last_rounds_changed_nothing_gets_no_automatic_retry_and_is_parked_after_the_hubs_last_try()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = PlanWithRetries(2, PlanRecoveryScope.AllowHubRescue);
        FakeStepAgent agent = FakeStepAgent.Replying();

        await RepairRunner(agent, _ => FailWith("widget::renders", "widget::clicks"), options, health,
            modeService: ModeService(FleetMode.Conservative)).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Empty(AutoRetriesOf(after));
        string message = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked).Detail;
        Assert.Contains("Failing at the end of every pass: widget::clicks; widget::renders.", message, StringComparison.Ordinal);
        Assert.Contains("rounds changed nothing in the project", message, StringComparison.Ordinal);
        Assert.Contains("The hub has had its one last try too.", message, StringComparison.Ordinal);
        Assert.Single(HubLastTriesOf(after));
    }

    [Fact]
    public async Task A_step_that_is_not_retried_because_it_would_repeat_says_so_and_names_the_closed_hub()
    {
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        PlanRecord plan = PlanWithRetries(2, PlanRecoveryScope.WorkerOnly);

        await RepairRunner(FakeStepAgent.Replying(), _ => FailWith("widget::renders", "widget::clicks"), options, health,
            modeService: ModeService(FleetMode.Conservative)).RunPlanAsync(plan.Id, default);

        string message = ParkedMessage(Store.Get(plan.Id)!);
        Assert.Contains("Still failing: widget::clicks; widget::renders.", message, StringComparison.Ordinal);
        Assert.Contains("recovery for this step is worker only", message, StringComparison.Ordinal);
        Assert.Contains("It was not tried again automatically", message, StringComparison.Ordinal);
        // One pass says nothing about the tests themselves.
        Assert.DoesNotContain("contradict", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pass_that_ends_with_the_failures_of_the_pass_before_is_the_last_one()
    {
        (PlanRecord after, _) = await RunWithFailuresPerPass(3, 6, 6, 6, 6);

        Assert.Single(AutoRetriesOf(after));
        string message = Assert.Single(after.Events!, runEvent => runEvent.Kind == RunEventKind.StepParked).Detail;
        Assert.Contains("In all it had 4 failed rounds in 2 passes.", message, StringComparison.Ordinal);
        Assert.Contains("Failing at the end of every pass: widget::case 1; widget::case 2; widget::case 3; widget::case 4; and 2 more.", message, StringComparison.Ordinal);
        Assert.Contains("the tests themselves may contradict the project", message, StringComparison.Ordinal);
        Assert.DoesNotContain("changed nothing", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Hub", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Idle_rounds_at_the_end_of_a_pass_make_another_pass_a_repeat_also_after_earlier_progress()
    {
        PlanRecord plan = PlanWithRetries(2);
        AddFailedRound(plan, "CodeProgress", "a\nb\nc");
        Store.AddEvent(plan.Id, RunEvents.AutomaticRetry(1, "again"));
        AddFailedRound(plan, "CodeProgress", "a\nb");
        AddFailedRound(plan, "Stall", "a\nb");
        Assert.False(WouldRepeat(plan, new PlanRunnerServices()));

        AddFailedRound(plan, "Stall", "a\nb");
        Assert.True(WouldRepeat(plan, new PlanRunnerServices()));

        AddFailedRound(plan, "CodeProgress", "a");
        Assert.False(WouldRepeat(plan, new PlanRunnerServices()));
    }

    [Fact]
    public void An_outage_in_the_last_pass_makes_another_pass_worth_it()
    {
        PlanRecord plan = StalledPlan();
        Assert.True(WouldRepeat(plan, new PlanRunnerServices()));

        Store.AddEvent(plan.Id, RunEvents.ForStep(1, 1, "standard", RunEventKind.Waiting, "The machine is away."));

        Assert.False(WouldRepeat(plan, new PlanRunnerServices()));
    }

    [Fact]
    public void Another_step_that_finished_meanwhile_makes_another_pass_worth_it()
    {
        PlanRecord plan = StalledPlan();
        Store.AddEvent(plan.Id, RunEvents.ForStep(2, 1, "standard", RunEventKind.StepDone, "Done."));

        Assert.False(WouldRepeat(plan, new PlanRunnerServices()));
    }

    [Fact]
    public void A_worker_the_step_has_not_used_makes_another_pass_worth_it_only_while_it_is_ready_and_allowed()
    {
        PlanRecord plan = StalledPlan();
        FleetOptions options = OptionsWithNodes(WorkspaceWorker("worker-a"), WorkspaceWorker("worker-b"));
        var health = new FleetHealthMonitor(options, TestHttpClientFactory.Healthy());
        var services = new PlanRunnerServices { Fleet = options, Health = health };
        Assert.False(WouldRepeat(plan, services));

        PlanStep pinned = plan.Steps[0] with { Machine = "worker-a" };
        Assert.True(RetryOutlook.WouldRepeat(plan, pinned, StepPass.Of(Store.Get(plan.Id)!, 1), services));

        health.MarkUnavailable("worker-b", "down");
        Assert.True(WouldRepeat(plan, services));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_hub_that_may_help_and_has_not_yet_makes_another_pass_worth_it(bool aggressive, bool repeats)
    {
        PlanRecord plan = StalledPlan(PlanRecoveryScope.AllowHubRescue);
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        Assert.Equal(repeats, WouldRepeat(plan, new PlanRunnerServices { Fleet = options, Health = health, Mode = ModeService(aggressive ? FleetMode.Aggressive : FleetMode.Conservative) }));
    }

    // A plan whose step ended its only pass with two rounds on worker-a that changed nothing.
    private PlanRecord StalledPlan(string scope = PlanRecoveryScope.WorkerOnly)
    {
        PlanRecord plan = PlanWithRetries(2, scope);
        AddFailedRound(plan, "Stall", "a\nb");
        AddFailedRound(plan, "Stall", "a\nb");
        return plan;
    }

    private bool WouldRepeat(PlanRecord plan, PlanRunnerServices services)
    {
        PlanRecord latest = Store.Get(plan.Id)!;
        return RetryOutlook.WouldRepeat(latest, latest.Steps[0], StepPass.Of(latest, 1), services);
    }

    private void AddFailedRound(PlanRecord plan, string failureClass, string failing) =>
        Store.AddEvent(plan.Id, RunEvents.ForStep(1, 1, "standard", RunEventKind.RoundClassified, "Round classified.")
            with { FailureClass = failureClass, FailureSignature = failing, FailureSignatureSize = failing.Split('\n').Length, Round = 1, ModelNode = "worker-a", WorkspaceNode = "worker-a" });

    private static FleetNodeConfig WorkspaceWorker(string name) =>
        new(name, $"http://{name}.example.test/v1", "m", "worker", "standard",
            Workspace: new FleetWorkerWorkspaceConfig($"{name}.example.test", "worker", "C:/fleet-test/worker-key.pem",
                "SHA256:synthetic-host-key", "/tmp/fleet-test/workspaces", "linux"));
}
