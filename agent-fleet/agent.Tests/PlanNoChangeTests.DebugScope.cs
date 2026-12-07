using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

public sealed partial class PlanNoChangeTestsDebug : PlanNoChangeTestBase
{
    [Fact]
    public void The_new_print_check_is_on_unless_a_setting_turns_it_off()
    {
        Assert.True(new HarnessOptions().EnableNewPrintCheck);
        Assert.False(HarnessOptions.FromSettings(name => name == "FLEET_HARNESS_ENABLE_NEW_PRINT_CHECK" ? "false" : null).EnableNewPrintCheck);
        Assert.Contains("EnableNewPrintCheck=on", new HarnessOptions().Describe(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("add request logging to the route")]
    [InlineData("print the result to the console")]
    [InlineData("Add a Logger")]
    public async Task A_step_that_asks_for_logging_or_printing_gets_no_round_for_a_new_print_call(string title)
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing(title, "app.js"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            WriteProjectFile("app.js", "const x = 1;\nconsole.log(\"request\");\n");
            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Single(agent.Calls);
        Assert.Equal(0, DebugRounds(plan.Id));
    }

    [Fact]
    public async Task A_step_that_only_mentions_output_still_gets_the_round()
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("return JSON output from the route", "app.js"));
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            WriteProjectFile("app.js", round == 1 ? "const x = 1;\nconsole.log(\"here\");\n" : "const x = 2;\n");
            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(1, DebugRounds(plan.Id));
    }

    [Fact]
    public async Task With_the_new_print_check_switched_off_only_the_DEBUG_rule_applies()
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit app", "app.js"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            WriteProjectFile("app.js", "const x = 1;\nconsole.log(\"here\");\n");
            return Task.FromResult("Changed app.");
        });
        var runner = new PlanRunnerBuilder(Store).WithAgent(agent).WithTools(RepairTools(Pass)).WithoutDelays()
            .WithHarness(new HarnessOptions(EnableNewPrintCheck: false)).Build();

        await runner.RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Single(agent.Calls);
        Assert.Equal(0, DebugRounds(plan.Id));
    }

    [Fact]
    public async Task A_test_file_that_prints_debug_output_gets_no_round()
    {
        WriteProjectFile("app.test.js", "test('x', () => {});\n");
        PlanRecord plan = OneStepPlan(StepListing("edit test", "app.test.js"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            WriteProjectFile("app.test.js", "test('x', () => { console.log(\"DEBUG: x\"); });\n");
            return Task.FromResult("Changed test.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Single(agent.Calls);
        Assert.Equal(0, DebugRounds(plan.Id));
    }

    [Fact]
    public async Task A_changed_markdown_file_that_shows_debug_output_in_a_code_sample_gets_no_round()
    {
        WriteProjectFile("README.md", "# Notes\n");
        PlanRecord plan = OneStepPlan(StepListing("document logging", "README.md"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            WriteProjectFile("README.md", "# Notes\n\n```js\nconsole.log(\"DEBUG: x\");\n```\n");
            return Task.FromResult("Documented.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Single(agent.Calls);
        Assert.Equal(0, DebugRounds(plan.Id));
    }

    [Fact]
    public async Task A_file_the_step_did_not_change_is_not_read_for_debug_output()
    {
        WriteProjectFile("other.js", "console.log(\"DEBUG: old\");\n");
        WriteProjectFile("a.js", "const a = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit a", "a.js"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            WriteProjectFile("a.js", "const a = 2;\n");
            return Task.FromResult("Changed a.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Single(agent.Calls);
        Assert.Equal(0, DebugRounds(plan.Id));
    }
}
