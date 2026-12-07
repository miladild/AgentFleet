namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsHealing : PlanRunnerTestBase
{
    [Fact]
    public async Task A_saved_check_that_never_finishes_is_healed_before_the_step_starts_and_costs_no_attempt()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = HealPlan("npm run dev");
        FakeStepAgent agent = Healer(_ => FakeStepAgent.Proposes("npm run build", "npm run dev starts a server and never exits"));
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        List<string> commands = [];

        await RepairRunner(agent, command =>
        {
            commands.Add(command);
            return command == "npm run build" ? Pass(command) : FailWith("npm run dev never ends");
        }, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("npm run build", after.Steps[0].Verify);
        Assert.Equal("npm run dev", after.Steps[0].OriginalVerify);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Equal(["npm run build"], commands);
        PlanRunEvent healed = Assert.Single(after.Events!, e => e.Kind == RunEventKind.CheckHealed);
        Assert.Equal("npm run dev", healed.CheckBefore);
        Assert.Equal("npm run build", healed.CheckAfter);
        Assert.Contains("never finishes", healed.Detail);
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.CheckFailed);
        Assert.DoesNotContain(after.Events!, e => RepairRungs.IsVerdictRound(e));

        // The hub audited, with the check, why it is suspect and where it runs; the step's own model got one message.
        FakeAuditCall audit = Assert.Single(agent.Audits);
        Assert.Equal(PlanRunnerToolPolicy.CheckAuditRole, audit.Role);
        Assert.Equal("heavy", audit.Tier);
        Assert.Equal("hub", audit.Machine);
        Assert.Contains("`npm run dev`", audit.Message);
        Assert.Contains("does not exit on its own", audit.Message);
        Assert.Contains("It runs on:", audit.Message);
        Assert.Single(agent.Calls);
    }

    [Fact]
    public async Task A_check_the_shell_cannot_parse_is_rewritten_with_the_same_program_and_arguments_in_the_same_round()
    {
        WriteProject(BuildAndTest);
        PlanRecord plan = HealPlan("npm run build && npm test");
        FakeStepAgent agent = Healer(_ => FakeStepAgent.Proposes("npm run build; if ($?) { npm test }", "PowerShell 5.1 has no &&"));
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        List<string> commands = [];

        await RepairRunner(agent, command =>
        {
            commands.Add(command);
            return command.Contains("&&", StringComparison.Ordinal) ? ParserError : Pass(command);
        }, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("npm run build; if ($?) { npm test }", after.Steps[0].Verify);
        Assert.Equal("npm run build && npm test", after.Steps[0].OriginalVerify);
        Assert.Equal(["npm run build && npm test", "npm run build; if ($?) { npm test }"], commands);
        PlanRunEvent healed = Assert.Single(after.Events!, e => e.Kind == RunEventKind.CheckHealed);
        Assert.Contains("Same programs and arguments", healed.Detail);
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.Single(agent.Calls);
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.CheckFailed);
        Assert.Contains("ParserError", Assert.Single(agent.Audits).Message);
    }

    [Fact]
    public async Task A_proposal_that_passes_without_the_work_is_refused_once_with_the_reason_and_the_step_parks()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = HealPlan("npm run dev");
        FakeStepAgent agent = Healer(_ => FakeStepAgent.Proposes("echo ok"));
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        await RepairRunner(agent, Pass, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(StepStatus.Parked, after.Steps[0].Status);
        Assert.Equal("npm run dev", after.Steps[0].Verify);
        Assert.Null(after.Steps[0].OriginalVerify);
        Assert.Empty(agent.Calls);
        Assert.Equal(2, agent.Audits.Count);
        Assert.Contains("The fleet refused `echo ok`", agent.Audits[1].Message);
        Assert.Equal(2, after.Events!.Count(e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "Refused"));
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.CheckHealed);
        PlanRunEvent blocked = Assert.Single(after.Events!, e => e.Kind == RunEventKind.PlanBlocked);
        Assert.Contains("could not change it by itself", blocked.Detail);
        Assert.Contains("echo ok", blocked.Detail);
    }

    [Fact]
    public async Task A_refused_proposal_gets_one_more_try_and_a_good_second_proposal_is_applied()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = HealPlan("npm run dev");
        FakeStepAgent agent = Healer(call => call.Number == 1 ? FakeStepAgent.Proposes("echo ok") : FakeStepAgent.Proposes("npm run build"));
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        await RepairRunner(agent, command => command == "npm run build" ? Pass(command) : FailWith("no"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("npm run build", after.Steps[0].Verify);
        Assert.Equal(2, agent.Audits.Count);
        Assert.Contains("only prints, waits", agent.Audits[1].Message);
    }

    [Fact]
    public async Task A_plan_set_to_ask_parks_the_step_with_the_proposal_and_heals_when_approved_to_fix_automatically()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = HealPlan("npm run dev", healChecks: PlanHealChecks.Ask);
        FakeStepAgent agent = Healer(_ => FakeStepAgent.Proposes("npm run build", "npm run dev never exits"));
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        Func<string, string> verify = command => command == "npm run build" ? Pass(command) : FailWith("no");

        await RepairRunner(agent, verify, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord parked = Store.Get(plan.Id)!;
        Assert.Equal(PlanHealChecks.Ask, parked.HealChecks);
        Assert.Equal(PlanStatus.Blocked, parked.Status);
        Assert.Equal("npm run dev", parked.Steps[0].Verify);
        Assert.Empty(agent.Calls);
        PlanRunEvent asked = Assert.Single(parked.Events!, e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "Asked");
        Assert.Contains("`npm run build`", asked.Detail);
        Assert.Contains("npm run build", parked.Steps[0].Note);
        Assert.DoesNotContain(parked.Events!, e => e.Kind == RunEventKind.CheckHealed);

        // The user answers by approving again with the fix-automatically setting.
        Store.Approve(plan.Id, healChecks: PlanHealChecks.Auto, autoRetries: 0);
        await RepairRunner(agent, verify, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord done = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, done.Status);
        Assert.Equal("npm run build", done.Steps[0].Verify);
        Assert.Equal("npm run dev", done.Steps[0].OriginalVerify);
    }

    [Fact]
    public async Task A_step_whose_check_was_already_changed_twice_stops_instead_of_changing_it_again()
    {
        WriteProject(BuildAndTest);
        PlanRecord plan = HealPlan("npm run build && npm test");
        string[] proposals = ["npm run build; npm test", "npm run build; if ($?) { npm test }", "cmd /c \"npm run build && npm test\""];
        int agentAuditNumber = 0;
        FakeStepAgent agent = Healer(call => FakeStepAgent.Proposes(proposals[agentAuditNumber++]));
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        // Every form of the check is one the shell rejects, so each heal is followed by another defect.
        await RepairRunner(agent, command => command.Contains("&&", StringComparison.Ordinal) || command.Contains(';') ? ParserError : Pass(command),
            options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(2, agent.Audits.Count);
        Assert.Equal(2, after.Events!.Count(e => e.Kind == RunEventKind.CheckHealed));
        Assert.Equal("npm run build; if ($?) { npm test }", after.Steps[0].Verify);
        Assert.Equal("npm run build && npm test", after.Steps[0].OriginalVerify);
        PlanRunEvent blocked = Assert.Single(after.Events!, e => e.Kind == RunEventKind.PlanBlocked);
        Assert.Contains("already changed 2 times", blocked.Detail);
    }

    [Fact]
    public async Task A_check_the_workers_shell_refuses_to_run_because_scripts_are_blocked_goes_through_cmd_and_nobody_changes_the_machine()
    {
        // Measured on a real worker: PowerShell's execution policy blocked npm.ps1, and the model that was left to deal with
        // it changed the account's policy. The fix is the same command through cmd, decided by the audit, not by the model.
        WriteProject("""{"scripts":{"test":"node --test"}}""");
        PlanRecord plan = HealPlan("npm run test");
        const string Blocked = "Exit code: 1\n--- stdout ---\n\n--- stderr ---\nnpm : File C:\\Program Files\\nodejs\\npm.ps1 cannot be loaded because running scripts is disabled on this system. " +
                               "For more information, see about_Execution_Policies.\nAt line:1 char:1\n+ CategoryInfo : SecurityError: (:) [], PSSecurityException";
        FakeStepAgent agent = Healer(_ => FakeStepAgent.Proposes("cmd /c \"npm run test\"", "PowerShell's execution policy blocks npm.ps1"));
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        List<string> commands = [];

        await RepairRunner(agent, command =>
        {
            commands.Add(command);
            return command.StartsWith("cmd /c", StringComparison.Ordinal) ? Pass(command) : Blocked;
        }, options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("cmd /c \"npm run test\"", after.Steps[0].Verify);
        Assert.Equal("npm run test", after.Steps[0].OriginalVerify);
        Assert.Equal(["npm run test", "cmd /c \"npm run test\""], commands);
        PlanRunEvent healed = Assert.Single(after.Events!, e => e.Kind == RunEventKind.CheckHealed);
        Assert.Contains("Same programs and arguments", healed.Detail);
        Assert.Contains("cannot run the check as written", healed.Detail);
        // No round was spent on it, and the audit was told what is allowed and what never is.
        Assert.Equal(1, after.Steps[0].Attempts);
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.CheckFailed);
        FakeAuditCall audit = Assert.Single(agent.Audits);
        Assert.Contains("running scripts is disabled", audit.Message);
        Assert.Contains("cmd /c", audit.Message);
        Assert.Contains("Never change a security setting", audit.Message);
    }
}
