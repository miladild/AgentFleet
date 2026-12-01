using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class FleetFunctionInvokerTests
{
    // Behaviour 7: Tool throws exception - InvalidOperationException completes, result contains error, journal records it.
    [Fact]
    public async Task T7_tool_throws_invalid_operation_exception_records_error()
    {
        var invoker = NewInvoker();
        var tool = AIFunctionFactory.Create((string path) =>
        {
            throw new InvalidOperationException("boom");
        }, "read_file", "Reads a file.");
        int callCount = 0;
        var model = new ScriptedModel(round =>
        {
            callCount++;
            return callCount <= 1 ? new FunctionCallContent("c" + round, "read_file", new Dictionary<string, object?> { ["path"] = "f" }) : null;
        });

        string contextId = NewContextId();
        string[] results = await RunAsync(invoker, model, tool, runner: false, contextId: contextId);

        Assert.NotEmpty(results);
        Assert.Contains("boom", results[0]);

        // Verify the journal recorded an error for that call
        IReadOnlyList<FleetContextEvent> events = Store.AllEvents(contextId);
        FleetContextEvent result = Assert.Single(events, e => e.Kind == FleetContextEventKind.ToolResult);
        Assert.True(ContextText.Bool(result.Payload, "isError"));
    }

    // Behaviour 7 variant 1: Tool throws OperationCanceledException with a live token - comes back as an error result AND is journaled as a tool error.
    // The Microsoft.Extensions.AI FunctionInvokingChatClient turns the exception into an error result for the model
    // when the cancellation token is NOT cancelled; the invoker journals it before rethrowing.
    [Fact]
    public async Task T7b1_A_tool_that_throws_OperationCanceledException_with_a_live_token_comes_back_as_an_error_result_and_is_journaled_as_a_tool_error()
    {
        var invoker = NewInvoker();
        var tool = AIFunctionFactory.Create((string path) =>
        {
            throw new OperationCanceledException("canceled");
        }, "read_file", "Reads a file.");
        int callCount = 0;
        var model = new ScriptedModel(round =>
        {
            callCount++;
            return callCount <= 1 ? new FunctionCallContent("c" + round, "read_file", new Dictionary<string, object?> { ["path"] = "f" }) : null;
        });

        string contextId = NewContextId();
        string[] results = await RunAsync(invoker, model, tool, runner: false, contextId: contextId);

        // With a live (not-cancelled) token, the exception is turned into an error result
        Assert.NotEmpty(results);
        Assert.NotEqual("", results[0]); // Error text is not empty

        // The tool's own cancellation is a failed call: the journal records it as an error (the caller did not cancel)
        IReadOnlyList<FleetContextEvent> events = Store.AllEvents(contextId);
        FleetContextEvent result = Assert.Single(events, e => e.Kind == FleetContextEventKind.ToolResult);
        Assert.True(ContextText.Bool(result.Payload, "isError"));
    }

    // Tool cancels itself while the caller's token is live: the invoker journals the error and rethrows.
    [Fact]
    public async Task A_tool_that_cancels_itself_with_a_live_token_is_journaled_as_an_error_and_the_exception_propagates()
    {
        var invoker = NewInvoker();
        var tool = AIFunctionFactory.Create((string path) =>
        {
            throw new OperationCanceledException("tool timed out");
        }, "read_file", "Reads a file.");
        var context = new FunctionInvocationContext
        {
            Function = tool,
            CallContent = new FunctionCallContent("c1", "read_file", new Dictionary<string, object?> { ["path"] = "f" }),
            Arguments = new AIFunctionArguments(new Dictionary<string, object?> { ["path"] = "f" }),
            Messages = [],
        };

        string contextId = NewContextId();
        using IDisposable scope = Scope(contextId);
        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await invoker.InvokeAsync(context, CancellationToken.None).AsTask());

        IReadOnlyList<FleetContextEvent> events = Store.AllEvents(contextId);
        FleetContextEvent result = Assert.Single(events, e => e.Kind == FleetContextEventKind.ToolResult);
        Assert.True(ContextText.Bool(result.Payload, "isError"));
    }

    // Behaviour 7 variant 2: Cancelled request propagates cancellation - exception escapes and no ToolResult is journaled.
    // When the cancellation token IS cancelled, the exception propagates out of GetResponseAsync.
    [Fact]
    public async Task T7b2_A_cancelled_request_propagates_cancellation()
    {
        var invoker = NewInvoker();
        var cts = new CancellationTokenSource();
        var tool = AIFunctionFactory.Create((string path) =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        }, "read_file", "Reads a file.");
        int callCount = 0;
        var model = new ScriptedModel(round =>
        {
            callCount++;
            return callCount <= 1 ? new FunctionCallContent("c" + round, "read_file", new Dictionary<string, object?> { ["path"] = "f" }) : null;
        });

        string contextId = NewContextId();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await RunAsync(invoker, model, tool, runner: false, contextId: contextId, cancellationToken: cts.Token);
        });

        // Verify the journal contains NO ToolResult event for that call
        IReadOnlyList<FleetContextEvent> events = Store.AllEvents(contextId);
        Assert.DoesNotContain(events, e => e.Kind == FleetContextEventKind.ToolResult);
    }
}
