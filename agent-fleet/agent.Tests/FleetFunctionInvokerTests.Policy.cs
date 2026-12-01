using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class FleetFunctionInvokerTests
{
    // Behaviour 1: Runner policy refusal returns the refusal text and ends the turn.
    [Fact]
    public async Task T1_runner_policy_refused_command_returns_refusal()
    {
        var invoker = NewInvoker();
        int runs = 0;
        var tool = AIFunctionFactory.Create((string command) => { runs++; return "ok"; }, "run_command", "Runs a command.");
        // "npm publish" is refused by the policy as it reaches a remote service
        var model = new ScriptedModel(round =>
            new FunctionCallContent("c" + round, "run_command", new Dictionary<string, object?> { ["command"] = "npm publish" }));

        string contextId = NewContextId();
        string[] results = await RunAsync(invoker, model, tool, runner: true, contextId: contextId);

        Assert.Equal(0, runs); // Tool never ran
        Assert.Equal(1, model.Requests); // Turn ended after first request
        Assert.NotEmpty(results);

        // Verify the result matches the policy's refusal message exactly
        string expected = PlanRunnerToolPolicy.Refusal("run_command", "npm publish")!;
        Assert.Equal(expected, results[0]);

        // Verify the journal recorded the refusal as an error
        IReadOnlyList<FleetContextEvent> events = Store.AllEvents(contextId);
        FleetContextEvent result = Assert.Single(events, e => e.Kind == FleetContextEventKind.ToolResult);
        Assert.True(ContextText.Bool(result.Payload, "isError"));
    }

    // Behaviour 1 control: The same command runs when policy allows it.
    [Fact]
    public async Task T1b_an_allowed_command_runs()
    {
        var invoker = NewInvoker();
        int runs = 0;
        var tool = AIFunctionFactory.Create((string command) => { runs++; return "output"; }, "run_command", "Runs a command.");
        // "npm test" is allowed by the policy
        int callCount = 0;
        var model = new ScriptedModel(round =>
        {
            callCount++;
            return callCount <= 1 ? new FunctionCallContent("c" + round, "run_command", new Dictionary<string, object?> { ["command"] = "npm test" }) : null;
        });

        string[] results = await RunAsync(invoker, model, tool, runner: true);

        Assert.Equal(1, runs); // Tool ran
        Assert.NotEmpty(results);
        Assert.Equal("output", results[0]);
    }

    // Behaviour 2: Non-runner request in planning phase that blocks the tool.
    [Fact]
    public async Task T2_plan_gate_blocks_write_tool_in_planning_phase()
    {
        var invoker = NewInvoker(planMode: true);
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path, string content) => { runs++; return "wrote"; }, "write_file", "Writes a file.");
        int callCount = 0;
        var model = new ScriptedModel(round =>
        {
            callCount++;
            return callCount <= 1 ? new FunctionCallContent("c" + round, "write_file", new Dictionary<string, object?> { ["path"] = "f", ["content"] = "x" }) : null;
        });

        string[] results = await RunAsync(invoker, model, tool, runner: false);

        Assert.Equal(0, runs); // Tool never ran (blocked by plan gate)
        Assert.NotEmpty(results);
        Assert.Equal(PlanGate.BlockedMessage("write_file"), results[0]);
    }

    // Behaviour 2 control: The same write_file runs when plan mode is off.
    [Fact]
    public async Task T2b_the_same_write_runs_when_plan_mode_is_off()
    {
        var invoker = NewInvoker(planMode: false);
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path, string content) => { runs++; return "wrote"; }, "write_file", "Writes a file.");
        int callCount = 0;
        var model = new ScriptedModel(round =>
        {
            callCount++;
            return callCount <= 1 ? new FunctionCallContent("c" + round, "write_file", new Dictionary<string, object?> { ["path"] = "f", ["content"] = "x" }) : null;
        });

        string[] results = await RunAsync(invoker, model, tool, runner: false);

        Assert.Equal(1, runs); // Tool ran
        Assert.NotEmpty(results);
        Assert.Equal("wrote", results[0]);
    }
}
