namespace AgentFleet.Tests;

public sealed partial class PlanRunnerTestsHealing : PlanRunnerTestBase
{
    [Fact]
    public async Task The_doctor_installs_what_the_project_declares_once_and_the_check_runs_again_without_costing_a_round()
    {
        WriteProject("""{"scripts":{"test":"jest"},"devDependencies":{"jest":"^29.0.0"}}""", "package-lock.json");
        PlanRecord plan = HealPlan("npm test");
        FakeStepAgent agent = Healer(_ => throw new InvalidOperationException("no audit is needed"));
        bool installed = false;
        List<string> commands = [];

        await RepairRunner(agent, command =>
        {
            commands.Add(command);
            if (command == "npm ci")
            {
                installed = true;
                return Pass(command);
            }

            return installed
                ? Pass(command)
                : "Exit code: 1\n--- stdout ---\n> jest\n'jest' is not recognized as an internal or external command,\noperable program or batch file.";
        }).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(["npm test", "npm ci", "npm test"], commands);
        Assert.DoesNotContain(commands, command => command.Contains("-g", StringComparison.Ordinal) || command.Contains("--global", StringComparison.Ordinal) ||
                                                   command.Contains("sudo", StringComparison.Ordinal));
        Assert.Equal(1, after.Steps[0].Attempts);
        PlanRunEvent repaired = Assert.Single(after.Events!, e => e.Kind == RunEventKind.EnvironmentRepaired);
        Assert.Equal("Repaired", repaired.FailureClass);
        Assert.Equal("node-modules", repaired.FailureSignature);
        Assert.Contains("`npm ci`", repaired.Detail);
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.CheckFailed);
        Assert.Empty(agent.Audits);
    }

    [Fact]
    public async Task Without_a_lock_file_the_doctor_uses_npm_install_and_a_repair_is_made_only_once_per_cause()
    {
        WriteProject("""{"scripts":{"test":"jest"},"devDependencies":{"jest":"^29.0.0"}}""");
        PlanRecord plan = HealPlan("npm test", scope: PlanRecoveryScope.WorkerOnly, files: ["a.cs"]);
        int calls = 0;
        FakeStepAgent agent = new((_, _, _) =>
        {
            File.WriteAllText(SourceFile, $"try {++calls}");
            return Task.FromResult("Worked on it.");
        });
        List<string> commands = [];

        // The install does not help: the failure stays. It is the model's to fix from here on.
        await RepairRunner(agent, command =>
        {
            commands.Add(command);
            return command == "npm install"
                ? Pass(command)
                : "Exit code: 1\n--- stdout ---\n'jest' is not recognized as an internal or external command,\noperable program or batch file.";
        }, roundsPerRung: 2).RunPlanAsync(plan.Id, default);

        Assert.Equal(1, commands.Count(command => command == "npm install"));
        Assert.DoesNotContain("npm ci", commands);
        Assert.Equal(PlanStatus.Blocked, Store.Get(plan.Id)!.Status);
        Assert.Equal(1, Store.Get(plan.Id)!.Events!.Count(e => e.Kind == RunEventKind.EnvironmentRepaired));
    }

    [Fact]
    public async Task A_module_the_project_does_not_declare_is_not_installed_by_the_fleet()
    {
        WriteProject("""{"scripts":{"test":"node --test"},"devDependencies":{"jest":"^29.0.0"}}""", "package-lock.json");
        PlanRecord plan = HealPlan("npm test", files: ["a.cs"]);
        int calls = 0;
        FakeStepAgent agent = new((_, _, _) =>
        {
            File.WriteAllText(SourceFile, $"try {++calls}");
            return Task.FromResult("Worked on it.");
        });
        List<string> commands = [];

        await RepairRunner(agent, command =>
        {
            commands.Add(command);
            return "Exit code: 1\n--- stdout ---\nError: Cannot find module 'left-pad'\nRequire stack:\n- src/index.js";
        }, roundsPerRung: 1).RunPlanAsync(plan.Id, default);

        Assert.All(commands, command => Assert.Equal("npm test", command));
        Assert.DoesNotContain(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.EnvironmentRepaired);
    }

    [Fact]
    public async Task A_project_that_uses_another_package_manager_is_not_repaired_and_the_model_is_told_exactly_what_is_missing()
    {
        WriteProject("""{"scripts":{"test":"jest"},"devDependencies":{"jest":"^29.0.0"}}""", "yarn.lock");
        PlanRecord plan = HealPlan("npm test", files: ["a.cs"]);
        int calls = 0;
        FakeStepAgent agent = new((_, _, _) =>
        {
            File.WriteAllText(SourceFile, $"try {++calls}");
            return Task.FromResult("Worked on it.");
        });
        List<string> commands = [];

        await RepairRunner(agent, command =>
        {
            commands.Add(command);
            return "Exit code: 1\n--- stdout ---\n'jest' is not recognized as an internal or external command,\noperable program or batch file.";
        }).RunPlanAsync(plan.Id, default);

        Assert.All(commands, command => Assert.Equal("npm test", command));
        PlanRunEvent note = Assert.Single(Store.Get(plan.Id)!.Events!, e => e.Kind == RunEventKind.EnvironmentRepaired);
        Assert.Equal("NotRepaired", note.FailureClass);
        Assert.Contains("yarn or pnpm", note.Detail);
        Assert.Contains(agent.Sessions[0].Messages.Skip(1), message => message.Text.Contains("Fleet note:", StringComparison.Ordinal));
    }
}
