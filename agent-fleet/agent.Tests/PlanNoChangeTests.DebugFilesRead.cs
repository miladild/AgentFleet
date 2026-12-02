using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanNoChangeTests
{
    [Fact]
    public async Task A_changed_file_inside_a_dependency_folder_is_not_read_for_debug_output()
    {
        WriteProjectFile("a.js", "const a = 1;\n");
        WriteProjectFile("node_modules/pkg/index.js", "module.exports = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit a", "a.js"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            WriteProjectFile("a.js", "const a = 2;\n");
            WriteProjectFile("node_modules/pkg/index.js", "console.log(\"DEBUG: vendored\");\n");
            return Task.FromResult("Changed a.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(0, DebugRounds(plan.Id));
    }

    [Fact]
    public async Task Only_the_first_forty_changed_files_are_read_for_debug_output()
    {
        string[] files = Enumerable.Range(1, 45).Select(number => $"f{number:00}.js").ToArray();
        foreach (string file in files) WriteProjectFile(file, "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit all", files));
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            foreach (string file in files)
            {
                WriteProjectFile(file, round == 1 ? "console.log(\"DEBUG: x\");\n" : "const x = 2;\n");
            }

            return Task.FromResult("Changed all.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Contains("; and 30 more.", agent.Sessions[0].Messages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task More_than_ten_debug_lines_name_ten_and_count_the_rest()
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit app", "app.js"));
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            var text = new System.Text.StringBuilder("const x = 1;\n");
            if (round == 1)
            {
                for (int number = 1; number <= 12; number++)
                {
                    text.Append($"console.log(\"DEBUG: {number}\");\n");
                }
            }
            else
            {
                text.Append("const x = 2;\n");
            }

            WriteProjectFile("app.js", text.ToString());
            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        string extra = agent.Sessions[0].Messages[1].Text;
        Assert.Contains("app.js:11 console.log(\"DEBUG: 10\");", extra, StringComparison.Ordinal);
        Assert.Contains("; and 2 more.", extra, StringComparison.Ordinal);
        Assert.DoesNotContain("app.js:12 ", extra, StringComparison.Ordinal);
        Assert.DoesNotContain("app.js:13 ", extra, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_final_check_of_a_longer_plan_gets_the_debug_round()
    {
        File.WriteAllText(Path.Combine(ProjectDirectory, "setup.json"), "");
        WriteProjectFile("validate.js", "const v = 1;\n");
        PlanRecord plan = Store.Approve(Store.Create(new PlanDraft("Two-step plan", "goal", ProjectDirectory, ["a"], ["q?"], ["r"], null, null,
            [
                TestSteps.Named("setup", "setup.json"),
                StepListing("validate", "validate.js")
            ])).Id)!;
        int validating = 0;
        var agent = new FakeStepAgent((prompt, _, _) =>
        {
            if (prompt.Contains("(1 of 2)", StringComparison.Ordinal))
            {
                WriteProjectFile("setup.json", "{}");
                return Task.FromResult("Set it up.");
            }

            validating++;
            WriteProjectFile("validate.js", validating == 1
                ? "const v = 1;\nconsole.log(\"DEBUG: v\");\n"
                : "const v = 2;\n");
            return Task.FromResult("Validated.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Equal(3, agent.Calls.Count);
        Assert.Equal(1, DebugRounds(plan.Id));
    }

    [Fact]
    public async Task The_tests_step_of_test_first_mode_gets_no_debug_round()
    {
        PlanRecord plan = OneStepPlan(new PlanStepInput("Write limits tests", "Reject zero", ["tests/LimitTests.cs"], "dotnet test", "standard",
            Kind: "tests"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            WriteProjectFile("tests/LimitTests.cs", "Console.WriteLine(\"DEBUG: limit\");\n");
            return Task.FromResult("Wrote the tests.");
        });
        var runner = new PlanRunnerBuilder(Store).WithAgent(new TestWriterAgent(agent)).WithTools(RepairTools(_ => TestsFailing))
            .WithoutDelays().WithTestFirst(TestFirstMode.On).Build();

        await runner.RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Single(agent.Calls);
        Assert.Equal(0, DebugRounds(plan.Id));
    }

    [Fact]
    public async Task The_unlisted_rule_goes_first_and_the_debug_rule_applies_on_the_next_passing_check()
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit app", "app.js"));
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            if (round == 1)
            {
                WriteProjectFile("app.js", "const x = 2;\nconsole.log(\"DEBUG: x\", x);\n");
                WriteProjectFile("scratch.js");
            }
            else if (round == 2)
            {
                WriteProjectFile("app.js", "const x = 3;\nconsole.log(\"DEBUG: x\", x);\n");
                File.Delete(Path.Combine(ProjectDirectory, "scratch.js"));
            }
            else
            {
                WriteProjectFile("app.js", "const x = 4;\n");
            }

            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(3, agent.Calls.Count);
        Assert.Equal(1, UnlistedRounds(plan.Id));
        Assert.Equal(1, DebugRounds(plan.Id));
        Assert.Contains("were created and are not part of this step: scratch.js", agent.Sessions[0].Messages[1].Text, StringComparison.Ordinal);
        Assert.Contains("these lines print debugging output: app.js:2", agent.Sessions[0].Messages[2].Text, StringComparison.Ordinal);
    }

    // Writes the plan's status into its file as the store reads it, for a test that needs a status the store would not set.
    private void SetStoredStatus(string planId, string status)
    {
        string path = Path.Combine(PlansDirectory, planId + ".json");
        var options = new System.Text.Json.JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
        };
        PlanRecord stored = System.Text.Json.JsonSerializer.Deserialize<PlanRecord>(File.ReadAllText(path), options)!;
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(stored with { Status = status }, options));
    }

    [Fact]
    public async Task After_a_user_retry_attempt_one_gets_the_debug_round_again()
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit app", "app.js"));
        int call = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            call++;
            WriteProjectFile("app.js", call % 2 == 1
                ? $"const x = {call};\nconsole.log(\"DEBUG: x\", x);\n"
                : $"const x = {call};\n");
            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);
        Assert.Equal(1, DebugRounds(plan.Id));

        // The first run ended with the plan done, and a done plan stays done in the store, so the blocked state is written to the file.
        SetStoredStatus(plan.Id, PlanStatus.Blocked);
        Store.Update(plan.Id, current => current with
        {
            Steps = current.Steps.Select(step => step with { Status = StepStatus.Failed }).ToList()
        });
        Store.RetryStep(plan.Id, 1);
        Store.Approve(plan.Id);

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(4, agent.Calls.Count);
        Assert.Equal(2, DebugRounds(plan.Id));
    }
}
