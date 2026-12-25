namespace AgentFleet.Tests;

// The plan-run limits from the settings, as a run uses them: the fleet-wide ones read when a run starts and written into the
// run log, the attempts a step gets, the run deadline of a plan without one, and a machine's own attempt time on that machine.
public sealed class PlanRunnerTestsLimits : PlanRunnerTestBase
{
    private static PlanLimits Limits(FleetLimitsConfig config) => PlanLimits.Resolve(config, FleetSettings.Defaults);

    private static IEnumerable<PlanRunEvent> EventsOf(PlanRecord plan, string kind) =>
        (plan.Events ?? []).Where(runEvent => runEvent.Kind == kind);

    [Fact]
    public async Task Each_run_reads_the_limits_when_it_starts_and_writes_them_into_the_run_log()
    {
        PlanLimits limits = Limits(new FleetLimitsConfig(AttemptMinutes: 45, AttemptsPerStep: 4));
        PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(FakeStepAgent.Replying()).WithChecks(Pass).WithoutDelays()
            .WithLimits(() => limits).Build();

        PlanRecord first = ApprovedPlan(Step("first"));
        await runner.RunPlanAsync(first.Id, default);
        limits = Limits(new FleetLimitsConfig(StepMinutes: 90));
        PlanRecord second = ApprovedPlan(Step("second"));
        await runner.RunPlanAsync(second.Id, default);

        string firstOptions = Assert.Single(EventsOf(Store.Get(first.Id)!, "harness-options")).Detail;
        Assert.EndsWith(
            "; limits: attemptMinutes=45 (fleet), stepMinutes=240 (default), runHours=8 (default), toolCallsPerRound=25 (default), roundsPerStage=3 (default), attemptsPerStep=4 (fleet), modelWaitMinutes=10 (default)",
            firstOptions, StringComparison.Ordinal);
        string secondOptions = Assert.Single(EventsOf(Store.Get(second.Id)!, "harness-options")).Detail;
        Assert.Contains("limits: attemptMinutes=30 (default), stepMinutes=90 (fleet)", secondOptions, StringComparison.Ordinal);
        PlanRunEvent started = Assert.Single(EventsOf(Store.Get(second.Id)!, RunEventKind.AttemptStarted));
        Assert.Equal("Attempt time limit: 30 minutes (default).", started.Detail);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_step_that_keeps_failing_gets_the_attempts_the_settings_give(int attempts)
    {
        PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(FakeStepAgent.Replying()).WithChecks(Fail).WithoutDelays()
            .WithRoundsPerRung(1).WithLimits(() => Limits(new FleetLimitsConfig(RoundsPerStage: 1, AttemptsPerStep: attempts))).Build();
        PlanRecord plan = ApprovedPlan(Step("never passes"));

        await runner.RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.NotEqual(StepStatus.Done, after.Steps[0].Status);
        Assert.Equal(attempts, EventsOf(after, RunEventKind.AttemptStarted).Max(runEvent => runEvent.Attempt));
    }

    [Fact]
    public async Task A_plan_without_a_run_deadline_gets_the_run_time_in_effect_when_its_run_starts()
    {
        var now = new DateTimeOffset(2026, 3, 1, 6, 0, 0, TimeSpan.Zero);
        PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(FakeStepAgent.Replying()).WithChecks(Pass).WithoutDelays()
            .WithUtcNow(() => now).WithLimits(() => Limits(new FleetLimitsConfig(RunHours: 2))).Build();
        PlanRecord plan = ApprovedPlan(Step("quick"));
        Store.Update(plan.Id, current => current with { RunDeadlineUtc = null });

        await runner.RunPlanAsync(plan.Id, default);

        Assert.Equal(now + TimeSpan.FromHours(2), Store.Get(plan.Id)!.RunDeadlineUtc);
    }

    [Fact]
    public async Task An_attempt_on_a_machine_with_its_own_attempt_time_uses_it_and_says_so()
    {
        var setup = NewWorkerSyncPlan();
        var workspaces = new FakeWorkerWorkspaceManager(NothingToRecover);
        await ScratchProject.RunAsync(setup.Project, async () =>
        {
            PlanRunner runner = new PlanRunnerBuilder(Store).WithAgent(FakeStepAgent.Replying()).WithChecks(Pass).WithoutDelays()
                .WithTransientDelay(_ => TimeSpan.Zero).OnWorker(setup.Options, setup.Health, workspaces)
                .WithLimits(() => Limits(new FleetLimitsConfig(AttemptMinutes: 20)),
                    machine => machine == "worker-a" ? 90 : null)
                .Build();

            await runner.RunPlanAsync(setup.Plan.Id, default);

            PlanRecord after = Store.Get(setup.Plan.Id)!;
            Assert.Equal(PlanStatus.Done, after.Status);
            PlanRunEvent started = Assert.Single(EventsOf(after, RunEventKind.AttemptStarted));
            Assert.Equal("worker-a", started.Node);
            Assert.EndsWith("Attempt time limit: 90 minutes (machine).", started.Detail, StringComparison.Ordinal);
        });
    }
}
