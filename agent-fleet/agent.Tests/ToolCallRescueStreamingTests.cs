using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace AgentFleet.Tests;

/// <summary>
/// Characterization of the streaming path of the tool-call rescue wrapper: what it yields, in which order, and when it pulls
/// from the model. These pin today's behaviour so the method can be split into smaller parts without changing it.
/// </summary>
public sealed class ToolCallRescueStreamingTests
{
    private static readonly ChatMessage[] Question = [new(ChatRole.User, "hello")];

    // Yields its updates one at a time and records each pull, so a test can see when the wrapper asks for the next one.
    private sealed class ScriptedClient(params ChatResponseUpdate[] updates) : IChatClient
    {
        public List<string> Events { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (ChatResponseUpdate update in updates)
            {
                Events.Add("model:" + update.Text);
                yield return update;
            }

            Events.Add("model:end");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static ChatResponseUpdate Text(string text, string responseId = "r1") =>
        new(ChatRole.Assistant, text) { ResponseId = responseId, MessageId = "m1" };

    private static ChatResponseUpdate Structured(string responseId = "r1") =>
        new(ChatRole.Assistant, new List<AIContent> { new FunctionCallContent("c1", "ls") }) { ResponseId = responseId, MessageId = "m1" };

    private static ChatOptions WithTools() => new() { Tools = [AIFunctionFactory.Create(() => "ok", "noop", "A tool.")] };

    private static async Task<List<ChatResponseUpdate>> Stream(IChatClient client, bool withTools, ILogger logger)
    {
        var outputs = new List<ChatResponseUpdate>();
        await foreach (ChatResponseUpdate update in new ToolCallRescueChatClient(client, logger)
            .GetStreamingResponseAsync(Question, withTools ? WithTools() : null))
        {
            outputs.Add(update);
        }

        return outputs;
    }

    [Fact]
    public async Task Without_tools_each_update_is_passed_through_as_the_same_instance_as_it_arrives()
    {
        ChatResponseUpdate first = Text("Hello");
        ChatResponseUpdate second = Text(" <function=ls>");
        var client = new ScriptedClient(first, second);
        var logger = new ContextWindowTestHelper.CollectingLogger();

        var outputs = new List<ChatResponseUpdate>();
        await foreach (ChatResponseUpdate update in new ToolCallRescueChatClient(client, logger).GetStreamingResponseAsync(Question))
        {
            outputs.Add(update);
            client.Events.Add("got:" + update.Text);
        }

        Assert.Equal(2, outputs.Count);
        Assert.Same(first, outputs[0]);
        Assert.Same(second, outputs[1]);
        Assert.Equal(new[] { "model:Hello", "got:Hello", "model: <function=ls>", "got: <function=ls>", "model:end" }, client.Events);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public async Task Short_text_is_held_back_until_more_text_arrives_and_then_released_in_order()
    {
        var logger = new ContextWindowTestHelper.CollectingLogger();

        var outputs = await Stream(new ScriptedClient(Text("Hello", "r1"), Text(" world", "r2")), withTools: true, logger);

        Assert.Equal(2, outputs.Count);
        Assert.Equal("He", outputs[0].Text);
        Assert.Equal("r2", outputs[0].ResponseId);
        Assert.Equal("llo world", outputs[1].Text);
        Assert.Equal("r2", outputs[1].ResponseId);
        Assert.All(outputs, update => Assert.Equal(ChatRole.Assistant, update.Role));
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public async Task Interleaving_with_tools_pulls_the_model_only_when_the_wrapper_needs_more_text()
    {
        var client = new ScriptedClient(Text("Hello"), Text(" world"));
        var logger = new ContextWindowTestHelper.CollectingLogger();

        await foreach (ChatResponseUpdate update in new ToolCallRescueChatClient(client, logger).GetStreamingResponseAsync(Question, WithTools()))
        {
            client.Events.Add("got:" + update.Text);
        }

        Assert.Equal(new[] { "model:Hello", "model: world", "got:He", "model:end", "got:llo world" }, client.Events);
    }

    [Fact]
    public async Task A_long_chunk_is_forwarded_except_its_last_nine_characters_which_are_released_at_the_end()
    {
        var outputs = await Stream(new ScriptedClient(Text("abcdefghijklmnop")), withTools: true, new ContextWindowTestHelper.CollectingLogger());

        Assert.Equal(new[] { "abcdefg", "hijklmnop" }, outputs.Select(update => update.Text).ToArray());
    }

    [Fact]
    public async Task Marker_in_one_chunk_yields_the_prose_before_it_then_the_rescued_call_last()
    {
        var logger = new ContextWindowTestHelper.CollectingLogger();

        var outputs = await Stream(
            new ScriptedClient(Text("Let me check. <function=search><parameter=q>x</parameter></function>", "r7")),
            withTools: true, logger);

        Assert.Equal(2, outputs.Count);
        Assert.Equal("Let me check. ", outputs[0].Text);
        Assert.Equal("r7", outputs[0].ResponseId);
        Assert.Equal("search", Assert.IsType<FunctionCallContent>(Assert.Single(outputs[1].Contents)).Name);
        Assert.Equal("x", Assert.IsType<FunctionCallContent>(outputs[1].Contents[0]).Arguments!["q"]);
        Assert.Equal(ChatFinishReason.ToolCalls, outputs[1].FinishReason);
        Assert.Equal("r7", outputs[1].ResponseId);
        Assert.Single(logger.Warnings);
        Assert.Contains("(search)", logger.Warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_marker_split_across_two_chunks_is_still_found_and_rescued()
    {
        var logger = new ContextWindowTestHelper.CollectingLogger();

        var outputs = await Stream(
            new ScriptedClient(Text("Okay <fun"), Text("ction=ls><parameter=path>a</parameter></function>")),
            withTools: true, logger);

        Assert.Equal(2, outputs.Count);
        Assert.Equal("Okay ", outputs[0].Text);
        Assert.Equal("ls", Assert.IsType<FunctionCallContent>(Assert.Single(outputs[1].Contents)).Name);
        Assert.Equal(ChatFinishReason.ToolCalls, outputs[1].FinishReason);
        Assert.Single(logger.Warnings);
    }

    [Fact]
    public async Task A_marker_that_cannot_be_parsed_forwards_the_raw_text_with_a_warning()
    {
        var logger = new ContextWindowTestHelper.CollectingLogger();

        var outputs = await Stream(new ScriptedClient(Text("Use ", "r3"), Text("<function= for calls, ok", "r4")), withTools: true, logger);

        Assert.Equal(2, outputs.Count);
        Assert.Equal("Use ", outputs[0].Text);
        Assert.Equal("<function= for calls, ok", outputs[1].Text);
        Assert.Equal("r4", outputs[1].ResponseId);
        Assert.Null(outputs[1].FinishReason);
        Assert.Single(logger.Warnings);
        Assert.Contains("could not parse", logger.Warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_structured_update_releases_held_text_first_and_then_passes_through_unchanged()
    {
        ChatResponseUpdate structured = Structured();

        var outputs = await Stream(new ScriptedClient(Text("Hi"), structured, Text("done")), withTools: true, new ContextWindowTestHelper.CollectingLogger());

        Assert.Equal(3, outputs.Count);
        Assert.Equal("Hi", outputs[0].Text);
        Assert.Same(structured, outputs[1]);
        Assert.Equal("done", outputs[2].Text);
    }

    [Fact]
    public async Task A_structured_update_during_a_suppressed_call_passes_through_before_the_rescued_call()
    {
        ChatResponseUpdate structured = Structured();
        var logger = new ContextWindowTestHelper.CollectingLogger();

        var outputs = await Stream(
            new ScriptedClient(Text("<function=ls><parameter=path>a</parameter>"), structured, Text("</function>")),
            withTools: true, logger);

        Assert.Equal(2, outputs.Count);
        Assert.Same(structured, outputs[0]);
        Assert.Equal("ls", Assert.IsType<FunctionCallContent>(Assert.Single(outputs[1].Contents)).Name);
        Assert.Equal(ChatFinishReason.ToolCalls, outputs[1].FinishReason);
        Assert.Single(logger.Warnings);
    }

    [Fact]
    public async Task An_empty_model_stream_with_tools_yields_nothing_and_does_not_warn()
    {
        var logger = new ContextWindowTestHelper.CollectingLogger();

        var outputs = await Stream(new ScriptedClient(), withTools: true, logger);

        Assert.Empty(outputs);
        Assert.Empty(logger.Warnings);
    }
}
