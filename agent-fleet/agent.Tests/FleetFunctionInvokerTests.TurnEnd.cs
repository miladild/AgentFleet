using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class FleetFunctionInvokerTests
{
    // Behaviour 3: Loop guard marker for runner, not for non-runner.
    [Fact]
    public async Task T3_loop_guard_marker_only_for_runner_on_repeated_failure()
    {
        var invoker = NewInvoker();
        int toolRuns = 0;
        var tool = AIFunctionFactory.Create((string path) => { toolRuns++; return "Error: no such file"; }, "read_file", "Reads a file.");
        var model = new ScriptedModel(round =>
            new FunctionCallContent("c" + round, "read_file", new Dictionary<string, object?> { ["path"] = "f" }));

        // Runner request: should get marker on 3rd failure
        string[] runnerResults = await RunAsync(invoker, model, tool, runner: true);

        Assert.True(runnerResults.Length >= 3, "Expected at least 3 results, got " + runnerResults.Length);
        Assert.Equal(runnerResults.Length, toolRuns); // Verify tool ran for each result
        Assert.DoesNotContain(ToolLoopGuard.Marker, runnerResults[0]);
        Assert.DoesNotContain(ToolLoopGuard.Marker, runnerResults[1]);
        Assert.Contains(ToolLoopGuard.Marker, runnerResults[2]);
        Assert.Equal(5, model.Requests); // Fifth request ends the turn

        // Non-runner request: no marker even on repeated failures
        toolRuns = 0;
        model = new ScriptedModel(round =>
            round < 10 ? new FunctionCallContent("c" + round, "read_file", new Dictionary<string, object?> { ["path"] = "f" }) : null);

        string[] nonRunnerResults = await RunAsync(invoker, model, tool, runner: false);

        Assert.True(nonRunnerResults.Length >= 5, "Expected at least 5 results before checking marker absence");
        Assert.All(nonRunnerResults, result => Assert.DoesNotContain(ToolLoopGuard.Marker, result));
    }

    // Behaviour 4: Non-runner request with plan mode off: propose_plan returning "Plan saved" ends the turn.
    [Fact]
    public async Task T4_non_runner_propose_plan_returning_plan_saved_ends_the_turn()
    {
        var invoker = NewInvoker(planMode: false);
        int runs = 0;
        var tool = AIFunctionFactory.Create((string planName, string content) => { runs++; return "Plan saved. [plan:abc]"; }, "propose_plan", "Proposes a plan.");
        int callCount = 0;
        var model = new ScriptedModel(round =>
        {
            callCount++;
            return callCount <= 1 ? new FunctionCallContent("c" + round, "propose_plan", new Dictionary<string, object?> { ["planName"] = "plan1", ["content"] = "steps" }) : null;
        });

        string[] results = await RunAsync(invoker, model, tool, runner: false);

        Assert.Equal(1, runs); // Tool ran
        Assert.Equal(1, model.Requests); // Turn ended after first request
        Assert.NotEmpty(results);
        Assert.Equal("Plan saved. [plan:abc]", results[0]);
    }

    // Behaviour 4 control: The same tool returns "Plan not saved" and model continues asking.
    [Fact]
    public async Task T4b_non_runner_propose_plan_returning_plan_not_saved_continues_the_turn()
    {
        var invoker = NewInvoker(planMode: false);
        int runs = 0;
        var tool = AIFunctionFactory.Create((string planName, string content) => { runs++; return "Plan not saved"; }, "propose_plan", "Proposes a plan.");
        var model = new ScriptedModel(round =>
            round == 0 ? new FunctionCallContent("c" + round, "propose_plan", new Dictionary<string, object?> { ["planName"] = "plan1", ["content"] = "steps" }) : null);

        string[] results = await RunAsync(invoker, model, tool, runner: false);

        Assert.Equal(1, runs); // Tool ran once
        Assert.Equal(2, model.Requests); // Model was asked twice (first for tool call, second got null)
    }

    // Behaviour 5: Runner request with propose_check ends the turn (with CheckAuditRole).
    [Fact]
    public async Task T5_runner_propose_check_ends_the_turn()
    {
        var invoker = NewInvoker();
        int runs = 0;
        var tool = AIFunctionFactory.Create((string check, string why) => { runs++; return "Received."; }, "propose_check", "Proposes a check.");
        int callCount = 0;
        var model = new ScriptedModel(round =>
        {
            callCount++;
            return callCount <= 1 ? new FunctionCallContent("c" + round, "propose_check", new Dictionary<string, object?> { ["check"] = "exit 0", ["why"] = "was wrong" }) : null;
        });

        string[] results = await RunAsync(invoker, model, tool, runner: true, role: PlanRunnerToolPolicy.CheckAuditRole);

        Assert.Equal(1, runs); // Tool ran
        Assert.Equal(1, model.Requests); // Turn ended after first request
    }

    // Behaviour 5 control: Runner with different tool (list_directory) and model continues asking.
    [Fact]
    public async Task T5b_runner_list_directory_continues_the_turn()
    {
        var invoker = NewInvoker();
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path) => { runs++; return "a.cs\nb.cs"; }, "list_directory", "Lists a directory.");
        var model = new ScriptedModel(round =>
            round == 0 ? new FunctionCallContent("c" + round, "list_directory", new Dictionary<string, object?> { ["path"] = "src" }) : null);

        string[] results = await RunAsync(invoker, model, tool, runner: true, role: PlanRunnerToolPolicy.CheckAuditRole);

        Assert.Equal(1, runs); // Tool ran once
        Assert.Equal(2, model.Requests); // Model was asked twice (first for tool call, second got null)
    }
}
