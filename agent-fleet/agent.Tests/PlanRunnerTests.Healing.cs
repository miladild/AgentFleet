namespace AgentFleet.Tests;

/// <summary>
/// Healing what is not the work: a check that is broken (rather than failing) is healed by an audit and a guard, and a
/// machine without the project's own dependencies gets them installed, both without spending a round. Fake agent, fake hub
/// (the auditor is the agent's own scripted answer), real project folder.
/// This file covers which machine performs the audit; PlanRunnerTests.HealingChecks.cs covers the heal itself,
/// PlanRunnerTests.HealingReports.cs the reports and timeouts, and PlanRunnerTests.HealingEnvironment.cs the installs.
/// </summary>
public sealed partial class PlanRunnerTestsHealing : PlanRunnerTestBase
{
    [Fact]
    public async Task Conservative_mode_keeps_check_audits_on_the_worker_and_explains_why()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = HealPlan("npm run dev", machine: "worker-a");
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        FleetModeService mode = ModeService(FleetMode.Conservative);
        FakeStepAgent agent = Healer(_ => FakeStepAgent.Proposes("npm run build"));

        await RepairRunner(agent, command => command == "npm run build" ? Pass(command) : FailWith("not run"), options, health,
            modeService: mode).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        FakeAuditCall audit = Assert.Single(agent.Audits);
        Assert.Equal("worker-a", audit.Machine);
        Assert.Equal("standard", audit.Tier);
        Assert.Contains(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "Started" &&
            e.Detail.Contains("Hub mode is Conservative, so the hub only gets one last try", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Aggressive_mode_keeps_check_audits_on_the_hub()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = HealPlan("npm run dev", machine: "worker-a");
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        FleetModeService mode = ModeService(FleetMode.Aggressive);
        FakeStepAgent agent = Healer(_ => FakeStepAgent.Proposes("npm run build"));

        await RepairRunner(agent, command => command == "npm run build" ? Pass(command) : FailWith("not run"), options, health,
            modeService: mode).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        FakeAuditCall audit = Assert.Single(agent.Audits);
        Assert.Equal("hub", audit.Machine);
        Assert.Equal("heavy", audit.Tier);
    }

    [Fact]
    public async Task With_worker_only_scope_the_audit_goes_to_the_worker_that_did_the_work_and_never_the_hub()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = HealPlan("npm run dev", scope: PlanRecoveryScope.WorkerOnly, machine: "worker-a");
        FakeStepAgent agent = Healer(_ => FakeStepAgent.Proposes("npm run build"));
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        await RepairRunner(agent, command => command == "npm run build" ? Pass(command) : FailWith("no"), options, health).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        FakeAuditCall audit = Assert.Single(agent.Audits);
        Assert.Equal("standard", audit.Tier);
        Assert.Equal("worker-a", audit.Machine);
    }

    [Fact]
    public async Task An_audit_that_cannot_run_parks_a_check_that_can_never_pass_and_says_so()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = HealPlan("npm run dev");
        FakeStepAgent agent = Healer(_ => throw new HttpRequestException("the hub is down"));
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        await RepairRunner(agent, Pass, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal("npm run dev", after.Steps[0].Verify);
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "Unavailable" && e.Detail.Contains("the hub is down"));
        Assert.Contains("the hub is down", Assert.Single(after.Events!, e => e.Kind == RunEventKind.PlanBlocked).Detail);
    }
}
