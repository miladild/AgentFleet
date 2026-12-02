using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanNoChangeTests
{
    [Fact]
    public async Task A_one_step_plan_runs_its_check_once_and_no_whole_project_check()
    {
        File.WriteAllText(Path.Combine(ProjectDirectory, "a.txt"), "old a");
        PlanRecord plan = OneStepPlan(Listed("edit a", FinalCheckCommand, "a.txt"));
        var commands = new List<string>();
        var agent = new FakeStepAgent((_, _, _) =>
        {
            File.WriteAllText(Path.Combine(ProjectDirectory, "a.txt"), "new a");
            return Task.FromResult("Changed a.");
        });

        await RepairRunner(agent, command => { commands.Add(command); return Pass(command); }).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(1, commands.Count(command => command == FinalCheckCommand));
        Assert.Equal(0, FinalCheckRounds(plan.Id));
    }

    [Fact]
    public async Task A_last_step_whose_check_is_the_same_as_this_steps_is_not_run_a_second_time()
    {
        SeedFiles("a.txt", "c.txt");
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("Two-step plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [
                Listed("first", FinalCheckCommand, "a.txt"),
                Listed("second", FinalCheckCommand, "c.txt")
            ])).Id)!;
        var commands = new List<string>();
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            WriteProjectFile(prompt.Contains("This step (1 of 2)", StringComparison.Ordinal) ? "a.txt" : "c.txt", "new");
            return Task.FromResult("Done.");
        });

        await RepairRunner(agent, command => { commands.Add(command); return Pass(command); }).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        // One run for each step's own check; the whole-project check would repeat the first step's check.
        Assert.Equal(2, commands.Count(command => command == FinalCheckCommand));
    }

    [Fact]
    public async Task A_last_step_without_a_check_means_no_whole_project_command_is_run()
    {
        SeedFiles("a.txt");
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("Two-step plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [
                Listed("first", "check1", "a.txt"),
                Listed("second", null, "c.txt")
            ])).Id)!;
        var commands = new List<string>();
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            WriteProjectFile(prompt.Contains("This step (1 of 2)", StringComparison.Ordinal) ? "a.txt" : "c.txt", "new");
            return Task.FromResult("Done.");
        });

        await RepairRunner(agent, command => { commands.Add(command); return Pass(command); }).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(["check1"], commands);
    }

    [Fact]
    public async Task A_last_step_check_the_command_policy_refuses_is_never_run_as_the_whole_project_check()
    {
        SeedFiles("a.txt");
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("Two-step plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [
                Listed("first", "check1", "a.txt"),
                Listed("second", "git status", "c.txt")
            ])).Id)!;
        var commands = new List<string>();
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            WriteProjectFile(prompt.Contains("This step (1 of 2)", StringComparison.Ordinal) ? "a.txt" : "c.txt", "new");
            return Task.FromResult("Done.");
        });

        await RepairRunner(agent, command => { commands.Add(command); return Pass(command); }).RunPlanAsync(plan.Id, default);

        Assert.Equal(["check1"], commands.Where(command => command != "git status"));
        Assert.Equal(1, agent.Calls.Count(call => call.Prompt.Contains("This step (1 of 2)", StringComparison.Ordinal)));
        Assert.Equal(0, FinalCheckRounds(plan.Id));
    }

    [Fact]
    public async Task A_tests_step_that_comes_last_is_not_run_as_the_whole_project_check()
    {
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("Test-first plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [
                Listed("Implement limits", "check1", "src/limits.cs"),
                new PlanStepInput("Write limits tests", "Reject zero", ["tests/LimitTests.cs"], "tests-cmd", "standard", Kind: "tests")
            ])).Id)!;
        var commands = new List<string>();
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            WriteProjectFile(prompt.Contains("This step (1 of 2)", StringComparison.Ordinal) ? "src/limits.cs" : "tests/LimitTests.cs", "content");
            return Task.FromResult("Done.");
        });
        var runner = new PlanRunnerBuilder(Store).WithAgent(new TestWriterAgent(agent)).WithTools(RepairTools(command =>
        {
            commands.Add(command);
            // Tests that fail are what a tests step requires, so the command fails every time it runs.
            return command == "tests-cmd" ? TestsFailing : Pass(command);
        })).WithoutDelays().WithTestFirst(TestFirstMode.On).Build();

        await runner.RunPlanAsync(plan.Id, default);

        Assert.Equal(0, FinalCheckRounds(plan.Id));
        Assert.Equal(1, commands.Count(command => command == "tests-cmd"));
    }

    [Fact]
    public async Task The_tests_step_of_test_first_mode_does_not_run_the_whole_project_check()
    {
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("Test-first plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [
                new PlanStepInput("Write limits tests", "Reject zero", ["tests/LimitTests.cs"], "tests-cmd", "standard", Kind: "tests"),
                Listed("Implement limits", FinalCheckCommand, "src/limits.cs")
            ])).Id)!;
        var commands = new List<string>();
        int testWrites = 0;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("This step (2 of 2)", StringComparison.Ordinal))
            {
                WriteProjectFile("src/limits.cs", "code");
            }
            else
            {
                WriteProjectFile("tests/LimitTests.cs", $"tests {++testWrites}");
            }

            return Task.FromResult("Done.");
        });
        var runner = new PlanRunnerBuilder(Store).WithAgent(new TestWriterAgent(agent)).WithTools(RepairTools(command =>
        {
            commands.Add(command);
            // The first run of the tests passes, which test-first mode refuses (the step is sent back); the second run fails as the
            // step requires; after the code is written the frozen tests pass.
            return command == "tests-cmd" && commands.Count(candidate => candidate == "tests-cmd") == 2 ? TestsFailing : Pass(command);
        })).WithoutDelays().WithTestFirst(TestFirstMode.On).Build();

        await runner.RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(1, commands.Count(command => command == FinalCheckCommand));
        Assert.Equal(0, FinalCheckRounds(plan.Id));
    }
}
