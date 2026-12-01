using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class FleetFunctionInvokerTests
{
    // The outcome tag says what the code path did, so words in a tool's own output (a file that says "refused") do not
    // change it.
    private async Task<string?> ToolOutcomeAsync(FleetFunctionInvoker invoker, ScriptedModel model, AITool tool, string toolName, bool runner)
    {
        var stopped = new List<Activity>();
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == FleetTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); }
        };
        ActivitySource.AddActivityListener(listener);

        await RunAsync(invoker, model, tool, runner: runner).WaitAsync(SafetyLimit);

        Activity span = Assert.Single(stopped, item => toolName.Equals(item.GetTagItem("fleet.tool")));
        return span.GetTagItem("fleet.tool_outcome") as string;
    }

    [Fact]
    public async Task A_tool_result_that_mentions_refused_is_still_tagged_ok()
    {
        var tool = AIFunctionFactory.Create((string path) => "connection refused by the remote host", "read_probe_file", "Reads.");
        var model = new ScriptedModel(round => round == 0 ? new FunctionCallContent("c0", "read_probe_file", new Dictionary<string, object?> { ["path"] = "f" }) : null);

        Assert.Equal("ok", await ToolOutcomeAsync(NewInvoker(), model, tool, "read_probe_file", runner: false));
    }

    [Fact]
    public async Task A_plan_gate_refusal_is_tagged_refused()
    {
        var tool = AIFunctionFactory.Create((string path, string content) => "wrote", "write_file", "Writes a file.");

        Assert.Equal("refused", await ToolOutcomeAsync(NewInvoker(planMode: true), OneWriteCall("write_file"), tool, "write_file", runner: false));
    }

    [Fact]
    public async Task A_runner_policy_refusal_is_tagged_refused()
    {
        var tool = AIFunctionFactory.Create((string command) => "ok", "run_command", "Runs a command.");
        var model = new ScriptedModel(round => new FunctionCallContent("c" + round, "run_command", new Dictionary<string, object?> { ["command"] = "npm publish" }));

        Assert.Equal("refused", await ToolOutcomeAsync(NewInvoker(), model, tool, "run_command", runner: true));
    }

    [Fact]
    public async Task A_rejected_chat_approval_is_tagged_approval_denied()
    {
        var stopped = new List<Activity>();
        using ActivityListener listener = new()
        {
            ShouldListenTo = source => source.Name == FleetTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => { lock (stopped) stopped.Add(activity); }
        };
        ActivitySource.AddActivityListener(listener);
        var approvals = NewApprovals();
        var invoker = NewInvoker(approvals: approvals, approvalLevel: "all");
        var tool = AIFunctionFactory.Create((string path, string content) => "wrote", "write_file", "Writes a file.");

        Task<string[]> turn = RunAsync(invoker, OneWriteCall("write_file"), tool, runner: false);
        PendingApproval waiting = (await ChatApprovalsTests.WaitForPendingAsync(approvals)).Single();
        Assert.True(approvals.Decide(waiting.Id, approve: false));
        await turn.WaitAsync(SafetyLimit);

        Activity span = Assert.Single(stopped, item => "write_file".Equals(item.GetTagItem("fleet.tool")));
        Assert.Equal("approval-denied", span.GetTagItem("fleet.tool_outcome"));
    }

    [Fact]
    public async Task A_tool_that_throws_is_tagged_error()
    {
        var tool = AIFunctionFactory.Create((string path) => { throw new InvalidOperationException("disk unavailable"); }, "read_probe_failing", "Reads.");
        var model = new ScriptedModel(round => round == 0 ? new FunctionCallContent("c0", "read_probe_failing", new Dictionary<string, object?> { ["path"] = "f" }) : null);

        Assert.Equal("error", await ToolOutcomeAsync(NewInvoker(), model, tool, "read_probe_failing", runner: false));
    }
}
