using Microsoft.Extensions.Logging.Abstractions;
using static AgentFleet.Tests.TestDoubles;

namespace AgentFleet.Tests;

/// <summary>
/// A passing check does not accept a step whose changed files still print debugging output: a print or log call that names DEBUG,
/// or a debugger statement. The worker gets one more round in the same conversation to remove those lines, once per attempt. The
/// step is accepted after that round even if lines remain, and the step-done note names them.
/// </summary>
public sealed partial class PlanNoChangeTestsDebug : PlanNoChangeTestBase
{
    private const string DebugKind = "debug-output";

    private int DebugRounds(string planId) => Store.Get(planId)?.Events?.Count(runEvent => runEvent.Kind == DebugKind) ?? 0;

    [Fact]
    public async Task A_passing_step_that_left_a_debug_print_gets_one_more_round_that_names_the_file_and_line()
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit app", "app.js"));
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            WriteProjectFile("app.js", round == 1 ? "const x = 1;\nconsole.log(\"DEBUG: x\", x);\n" : "const x = 1;\n");
            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.Single(agent.Sessions);
        Assert.Equal(1, DebugRounds(plan.Id));
        string extra = agent.Sessions[0].Messages[1].Text;
        Assert.Contains("these lines print debugging output: app.js:2 console.log(\"DEBUG: x\", x);", extra, StringComparison.Ordinal);
        Assert.Contains("Remove them with edit_file", extra, StringComparison.Ordinal);
        Assert.Contains(after.Events!, e => e.Kind == DebugKind && e.Detail.Contains("app.js:2", StringComparison.Ordinal));
        Assert.DoesNotContain(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("Debug output still in", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_debug_line_the_worker_keeps_after_the_round_is_accepted_and_the_step_done_note_names_it()
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit app", "app.js"));
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            WriteProjectFile("app.js", round == 1
                ? "const x = 1;\nconsole.log(\"DEBUG: x\", x);\n"
                : "const x = 2;\nconsole.log(\"DEBUG: x\", x);\n");
            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(StepStatus.Done, after.Steps[0].Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.Equal(1, DebugRounds(plan.Id));
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("Debug output still in: app.js:2.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_debug_round_is_given_once_per_attempt_and_lines_added_after_it_are_only_named_in_the_note()
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit app", "app.js"));
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            WriteProjectFile("app.js", round == 1
                ? "const x = 1;\nconsole.log(\"DEBUG: x\", x);\n"
                : "const x = 1;\nconsole.log(\"DEBUG: x\", x);\nconsole.log(\"DEBUG: y\");\n");
            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.Equal(1, DebugRounds(plan.Id));
        Assert.Contains(after.Events!, e => e.Kind == RunEventKind.StepDone && e.Detail.Contains("Debug output still in: app.js:2, app.js:3.", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("console.log(\"DEBUG: x\", x);")]
    [InlineData("console.debug(\"DEBUG\");")]
    [InlineData("console.error(\"DEBUG failed\");")]
    [InlineData("print(\"DEBUG: x\")")]
    [InlineData("println(\"DEBUG: x\")")]
    [InlineData("Console.WriteLine(\"DEBUG: x\");")]
    [InlineData("Debug.WriteLine(\"DEBUG: x\");")]
    [InlineData("logger.info(\"DEBUG: x\");")]
    [InlineData("    debugger;")]
    [InlineData("debugger")]
    public async Task A_print_or_log_call_naming_DEBUG_or_a_debugger_statement_gets_one_more_round(string line)
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit app", "app.js"));
        int round = 0;
        var agent = new FakeStepAgent((_, _, _) =>
        {
            round++;
            WriteProjectFile("app.js", round == 1 ? $"const x = 1;\n{line}\n" : "const x = 2;\n");
            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        PlanRecord after = Store.Get(plan.Id)!;
        Assert.Equal(PlanStatus.Done, after.Status);
        Assert.Equal(2, agent.Calls.Count);
        Assert.Equal(1, DebugRounds(plan.Id));
        Assert.Contains($"app.js:2 {line.Trim()}", agent.Sessions[0].Messages[1].Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("console.error(\"request failed\");")]
    [InlineData("logger.info(\"started\");")]
    [InlineData("Console.WriteLine(\"started\");")]
    [InlineData("println(\"started\")")]
    [InlineData("console.log")]
    [InlineData("const DEBUG = true;")]
    [InlineData("// DEBUG: temporary note")]
    [InlineData("debugger_mode = false;")]
    public async Task A_line_without_a_print_call_naming_the_uppercase_word_DEBUG_gets_no_round(string line)
    {
        WriteProjectFile("app.js", "const x = 1;\n");
        PlanRecord plan = OneStepPlan(StepListing("edit app", "app.js"));
        var agent = new FakeStepAgent((_, _, _) =>
        {
            WriteProjectFile("app.js", $"const x = 2;\n{line}\n");
            return Task.FromResult("Changed app.");
        });

        await RepairRunner(agent, _ => Pass("check")).RunPlanAsync(plan.Id, default);

        Assert.Equal(PlanStatus.Done, Store.Get(plan.Id)!.Status);
        Assert.Single(agent.Calls);
        Assert.Equal(0, DebugRounds(plan.Id));
    }
}
