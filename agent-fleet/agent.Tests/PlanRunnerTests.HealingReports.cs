namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsHealing : PlanRunnerTestBase
{
    [Fact]
    public async Task A_check_that_failed_on_its_merits_is_never_audited_or_edited()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.AllowHubRescue);
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();
        int calls = 0;
        FakeStepAgent agent = new((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "first try" : "fixed");
            return Task.FromResult("Worked on it.");
        })
        {
            Auditor = _ => FakeStepAgent.Proposes("echo ok")
        };

        // Output full of the words a broken check would have, none of which come from the shell: the project's own failures.
        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : "Exit code: 1\n--- stdout ---\nSyntaxError: Unexpected token '}'\nerror TS1005: ';' expected.\nAssertionError [ERR_ASSERTION]: expected 3 to equal 4\n" +
              "FAILED widget::renders\nCannot find module './missing' (a require in the model's own code)", options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Empty(agent.Audits);
        Assert.Equal("dotnet build", after.Steps[0].Verify);
        Assert.Null(after.Steps[0].OriginalVerify);
        Assert.DoesNotContain(after.Events!, e => e.Kind is RunEventKind.CheckHealed or RunEventKind.CheckAudit or RunEventKind.EnvironmentRepaired);
    }

    [Fact]
    public async Task A_model_that_reports_the_check_cannot_pass_triggers_an_audit_only_when_the_output_says_so()
    {
        WriteProject(BuildOnly);
        PlanRecord plan = HealPlan("npm run build -- --colour", files: ["a.cs"]);
        FakeStepAgent agent = new((_, _, _) =>
        {
            File.WriteAllText(SourceFile, "work");
            return Task.FromResult("Did the work.");
        })
        {
            CallsOf = _ =>
            [
                new AgentToolCall("report_blocker", new Dictionary<string, string?> { ["kind"] = "check_cannot_pass", ["evidence"] = "unrecognised option --colour" }),
                new AgentToolCall("report_blocker", new Dictionary<string, string?> { ["kind"] = "environment", ["evidence"] = "a second report in the same turn" })
            ],
            Auditor = _ => FakeStepAgent.Proposes("npm run build", "the build has no --colour option")
        };
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        await RepairRunner(agent, command => command == "npm run build"
            ? Pass(command)
            : "Exit code: 1\n--- stdout ---\nUsage: tsc [options]\nerror: unrecognised option --colour", options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("npm run build", after.Steps[0].Verify);
        PlanRunEvent reported = Assert.Single(after.Events!, e => e.Kind == RunEventKind.BlockerReported);
        Assert.Contains("counts as a hint", reported.Detail);
        Assert.Contains("The model doing the step reported: check_cannot_pass", Assert.Single(agent.Audits).Message);
        Assert.Equal(1, after.Steps[0].Attempts);
    }

    [Fact]
    public async Task A_report_the_output_does_not_support_is_recorded_and_not_acted_on_and_the_round_counts()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.AllowHubRescue);
        int calls = 0;
        FakeStepAgent agent = new((_, _, _) =>
        {
            File.WriteAllText(SourceFile, ++calls == 1 ? "first try" : "fixed");
            return Task.FromResult("Worked on it.");
        })
        {
            CallsOf = _ => [new AgentToolCall("report_blocker", new Dictionary<string, string?> { ["kind"] = "check_cannot_pass", ["evidence"] = "this check is impossible to satisfy" })],
            Auditor = _ => FakeStepAgent.Proposes("echo ok")
        };
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        await RepairRunner(agent, _ => File.ReadAllText(SourceFile).Contains("fixed", StringComparison.Ordinal)
            ? Pass("check")
            : FailWith("widget::renders"), options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Empty(agent.Audits);
        Assert.Contains("was not acted on", Assert.Single(after.Events!, e => e.Kind == RunEventKind.BlockerReported).Detail);
        Assert.Contains(after.Events!, e => RepairRungs.IsVerdictRound(e));
    }

    [Fact]
    public async Task A_check_that_timed_out_twice_with_the_same_output_is_audited_but_never_more_than_twice_when_nothing_is_wrong()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.AllowHubRescue);
        int calls = 0;
        FakeStepAgent agent = new((_, _, _) =>
        {
            File.WriteAllText(SourceFile, $"try {++calls}");
            return Task.FromResult("Worked on it.");
        });
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        await RepairRunner(agent, _ => "Error: command exceeded the 120s timeout and was killed.\n--- partial stdout ---\nlistening on 3000\n--- partial stderr ---\n",
            options, health, roundsPerRung: 4).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(2, agent.Audits.Count);
        Assert.Equal(2, after.Events!.Count(e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "NoDefect"));
        Assert.Equal("dotnet build", after.Steps[0].Verify);
        // The step went on for more rounds than that: the signal was simply no longer worth another call to the hub.
        Assert.True(after.Events!.Count(e => e.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed) >= 4);
    }

    [Fact]
    public async Task A_check_that_timed_out_twice_is_healed_when_the_audit_finds_a_replacement_that_keeps_the_tests()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.AllowHubRescue);
        int calls = 0;
        FakeStepAgent agent = new((_, _, _) =>
        {
            File.WriteAllText(SourceFile, $"try {++calls}");
            return Task.FromResult("Worked on it.");
        })
        {
            Auditor = _ => FakeStepAgent.Proposes("dotnet build --no-incremental", "a stuck incremental build")
        };
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        await RepairRunner(agent, command => command == "dotnet build --no-incremental"
            ? Pass(command)
            : "Error: command exceeded the 120s timeout and was killed.\n--- partial stdout ---\nBuilding...\n", options, health).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal("dotnet build --no-incremental", after.Steps[0].Verify);
        Assert.Equal("dotnet build", after.Steps[0].OriginalVerify);
    }

    [Fact]
    public async Task A_step_without_a_check_whose_file_was_never_created_fails_normally_and_is_not_audited()
    {
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("No check", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [new PlanStepInput("Write a.cs", "Write it", ["a.cs"], null, "standard")])).Id, autoRetries: 0)!;
        FakeStepAgent agent = new((_, _, _) => Task.FromResult("I did nothing."))
        {
            Auditor = _ => throw new InvalidOperationException("no audit is needed")
        };

        await RepairRunner(agent, Pass, roundsPerRung: 1).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Empty(agent.Audits);
        Assert.Contains(after.Events!, e => e.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed);
    }

    [Fact]
    public async Task A_false_alarm_costs_at_most_two_audits_even_for_a_sign_only_a_shell_can_give()
    {
        PlanRecord plan = RepairPlan(machine: null, PlanRecoveryScope.AllowHubRescue);
        int calls = 0;
        FakeStepAgent agent = new((_, _, _) =>
        {
            File.WriteAllText(SourceFile, $"try {++calls}");
            return Task.FromResult("Worked on it.");
        });
        (FleetOptions options, FleetHealthMonitor health) = HubFleet();

        // The words are a shell's, but the check ran: a test of the project printed them. The auditor sees a sound check.
        await RepairRunner(agent, _ => "Exit code: 1\n--- stdout ---\nFAILED widget::a\nThe syntax of the command is incorrect.", options, health, roundsPerRung: 4)
            .RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Blocked, after.Status);
        Assert.Equal(2, agent.Audits.Count);
        Assert.Equal(2, after.Events!.Count(e => e.Kind == RunEventKind.CheckAudit && e.FailureClass == "Started"));
        Assert.Equal("dotnet build", after.Steps[0].Verify);
        Assert.True(after.Events!.Count(e => e.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed) >= 4);
    }
}
