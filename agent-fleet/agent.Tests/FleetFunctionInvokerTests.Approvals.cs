using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class FleetFunctionInvokerTests
{
    // Chat approvals (see ChatApprovals): a chat tool that can change something waits for the user when the setting is on.
    // The plan runner, read-only tools and the fleet's own bookkeeping never wait.

    [Fact]
    public async Task With_chat_approvals_off_a_chat_tool_runs_without_asking()
    {
        var approvals = NewApprovals();
        var invoker = NewInvoker(approvals: approvals, approvalLevel: "off");
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path, string content) => { runs++; return "wrote"; }, "write_file", "Writes a file.");

        string[] results = await RunAsync(invoker, OneWriteCall("write_file"), tool, runner: false).WaitAsync(SafetyLimit);

        Assert.Equal(1, runs);
        Assert.Equal("wrote", results[0]);
        Assert.Empty(approvals.Pending());
    }

    [Fact]
    public async Task With_chat_approvals_on_a_chat_tool_waits_for_the_user_and_runs_once_approved()
    {
        var approvals = NewApprovals();
        var invoker = NewInvoker(approvals: approvals, approvalLevel: "all");
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path, string content) => { runs++; return "wrote"; }, "write_file", "Writes a file.");
        string contextId = NewContextId();

        Task<string[]> turn = RunAsync(invoker, OneWriteCall("write_file"), tool, runner: false, contextId: contextId);
        PendingApproval waiting = (await ChatApprovalsTests.WaitForPendingAsync(approvals)).Single();

        Assert.Equal(0, runs);
        Assert.Equal("write_file", waiting.Tool);
        Assert.Equal(contextId, waiting.ContextId);
        Assert.True(approvals.Decide(waiting.Id, approve: true));

        string[] results = await turn.WaitAsync(SafetyLimit);
        Assert.Equal(1, runs);
        Assert.Equal("wrote", results[0]);
    }

    [Fact]
    public async Task A_rejected_chat_tool_is_not_run_the_model_is_told_and_the_call_is_recorded_as_an_error()
    {
        var approvals = NewApprovals();
        var invoker = NewInvoker(approvals: approvals, approvalLevel: "all");
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path, string content) => { runs++; return "wrote"; }, "write_file", "Writes a file.");
        var model = OneWriteCall("write_file");
        string contextId = NewContextId();

        Task<string[]> turn = RunAsync(invoker, model, tool, runner: false, contextId: contextId);
        PendingApproval waiting = (await ChatApprovalsTests.WaitForPendingAsync(approvals)).Single();
        Assert.True(approvals.Decide(waiting.Id, approve: false));

        string[] results = await turn.WaitAsync(SafetyLimit);
        Assert.Equal(0, runs);
        Assert.Equal("The user did not approve running write_file.", results[0]);
        FleetContextEvent recorded = Assert.Single(Store.AllEvents(contextId), e => e.Kind == FleetContextEventKind.ToolResult);
        Assert.True(ContextText.Bool(recorded.Payload, "isError"));
        // The turn goes on after a refusal, so the model is asked again to answer.
        Assert.Equal(2, model.Requests);
    }

    [Fact]
    public async Task A_chat_tool_nobody_answers_is_not_run_and_the_model_is_told_it_was_not_approved_in_time()
    {
        var clock = new ManualClock();
        var approvals = NewApprovals(clock);
        var invoker = NewInvoker(approvals: approvals, approvalLevel: "all");
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path, string content) => { runs++; return "wrote"; }, "write_file", "Writes a file.");

        Task<string[]> turn = RunAsync(invoker, OneWriteCall("write_file"), tool, runner: false);
        await ChatApprovalsTests.WaitForPendingAsync(approvals);
        clock.Advance(TimeSpan.FromSeconds(240));

        string[] results = await turn.WaitAsync(SafetyLimit);
        Assert.Equal(0, runs);
        Assert.Equal("write_file was not approved in time.", results[0]);
        Assert.Empty(approvals.Pending());
    }

    [Fact]
    public async Task A_read_only_tool_never_waits_for_approval()
    {
        var approvals = NewApprovals();
        var invoker = NewInvoker(approvals: approvals, approvalLevel: "all");
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path) => { runs++; return "a.cs"; }, "read_file", "Reads a file.");
        var model = new ScriptedModel(round =>
            round == 0 ? new FunctionCallContent("c" + round, "read_file", new Dictionary<string, object?> { ["path"] = "f" }) : null);

        string[] results = await RunAsync(invoker, model, tool, runner: false).WaitAsync(SafetyLimit);

        Assert.Equal(1, runs);
        Assert.Equal("a.cs", results[0]);
        Assert.Empty(approvals.Pending());
    }

    [Theory]
    [InlineData("off", "write_file")]
    [InlineData("risky", "write_file")]
    [InlineData("all", "write_file")]
    [InlineData("off", "run_command")]
    [InlineData("risky", "run_command")]
    [InlineData("all", "run_command")]
    public async Task A_plan_runner_call_never_waits_for_approval(string level, string name)
    {
        var approvals = NewApprovals();
        var invoker = NewInvoker(approvals: approvals, approvalLevel: level);
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path, string content) => { runs++; return "ran"; }, name, "Test tool.");

        string[] results = await RunAsync(invoker, OneWriteCall(name), tool, runner: true).WaitAsync(SafetyLimit);

        Assert.Equal(1, runs);
        Assert.Equal("ran", results[0]);
        Assert.Empty(approvals.Pending());
    }

    [Theory]
    [InlineData("propose_plan")]
    [InlineData("record_decision")]
    public async Task Fleet_bookkeeping_never_waits_for_approval(string toolName)
    {
        var approvals = NewApprovals();
        // No tool counts as read-only here, so only the bookkeeping exemption can keep these calls from waiting.
        var invoker = NewInvoker(approvals: approvals, approvalLevel: "all", readOnly: new HashSet<string>());
        int runs = 0;
        var tool = AIFunctionFactory.Create((string value) => { runs++; return "noted"; }, toolName, "Bookkeeping.");
        int callCount = 0;
        var model = new ScriptedModel(round =>
        {
            callCount++;
            return callCount <= 1 ? new FunctionCallContent("c" + round, toolName, new Dictionary<string, object?> { ["value"] = "x" }) : null;
        });

        string[] results = await RunAsync(invoker, model, tool, runner: false).WaitAsync(SafetyLimit);

        Assert.Equal(1, runs);
        Assert.Equal("noted", results[0]);
        Assert.Empty(approvals.Pending());
    }

    [Theory]
    [InlineData("run_command")]
    [InlineData("run_git_command")]
    [InlineData("http_request")]
    public async Task Risky_command_and_network_tools_wait(string name)
    {
        var approvals = NewApprovals();
        var invoker = NewInvoker(approvals: approvals, approvalLevel: "risky");
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path, string content) => { runs++; return "ran"; }, name, "Test tool.");
        Task<string[]> turn = RunAsync(invoker, OneWriteCall(name), tool, runner: false);
        PendingApproval waiting = (await ChatApprovalsTests.WaitForPendingAsync(approvals)).Single();
        Assert.Equal(0, runs);
        Assert.Equal(name, waiting.Tool);
        Assert.True(approvals.Decide(waiting.Id, approve: true));
        Assert.Equal("ran", (await turn.WaitAsync(SafetyLimit))[0]);
        Assert.Equal(1, runs);
    }

    [Theory]
    [InlineData("risky", "write_file")]
    [InlineData("risky", "read_file")]
    [InlineData("off", "run_command")]
    public async Task Tools_outside_the_selected_level_run_without_waiting(string level, string name)
    {
        var approvals = NewApprovals();
        var invoker = NewInvoker(approvals: approvals, approvalLevel: level);
        int runs = 0;
        var tool = AIFunctionFactory.Create((string path, string content) => { runs++; return "ran"; }, name, "Test tool.");
        string[] results = await RunAsync(invoker, OneWriteCall(name), tool, runner: false).WaitAsync(SafetyLimit);
        Assert.Equal(1, runs);
        Assert.Equal("ran", results[0]);
        Assert.Empty(approvals.Pending());
    }

    [Fact]
    public async Task In_plan_mode_a_command_is_refused_before_anyone_is_asked()
    {
        var approvals = NewApprovals();
        var invoker = NewInvoker(planMode: true, approvals: approvals, approvalLevel: "risky");
        int runs = 0;
        var tool = AIFunctionFactory.Create((string command) => { runs++; return "ran"; }, "run_command", "Runs a command.");

        Assert.Equal("refused", await ToolOutcomeAsync(invoker, OneWriteCall("run_command"), tool, "run_command", runner: false));
        Assert.Equal(0, runs);
        Assert.Empty(approvals.Pending());
    }

    [Fact]
    public void No_risky_tool_is_read_only_or_fleet_bookkeeping()
    {
        Assert.Empty(FleetFunctionInvoker.RiskyTools.Intersect(PlanGate.BuiltInReadOnlyTools));
        foreach (string bookkeeping in new[] { "propose_plan", "record_decision", "search_context" })
        {
            Assert.DoesNotContain(bookkeeping, FleetFunctionInvoker.RiskyTools);
        }
    }
}
