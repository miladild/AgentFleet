using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>
/// What the log line of a plan round says about the calls to an engine that reports token counts only (Junie Local): the tokens it
/// read and wrote, how many of the prompt's tokens it already had in its cache, and two times the fleet measures itself, the wait
/// for the first word and the whole call. The clock is the test's, so every time here is exact.
/// </summary>
public sealed class EngineCallTimingTests
{
    private readonly ManualClock _clock = new();

    private static readonly ChatMessage[] Question = [new(ChatRole.User, "hello")];

    // The engine's side of a streamed call: each update arrives after its pause on the test's clock, and a failure ends the stream.
    private sealed class StreamingEngine(ManualClock clock, params (double Pause, ChatResponseUpdate Update)[] script) : ChatClientStub
    {
        public Exception? Failure { get; init; }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            foreach ((double pause, ChatResponseUpdate update) in script)
            {
                clock.Advance(TimeSpan.FromSeconds(pause));
                yield return update;
            }

            if (Failure is not null)
            {
                throw Failure;
            }
        }
    }

    // The engine's side of a whole answer: it takes its pause on the test's clock.
    private sealed class WholeEngine(ManualClock clock, double pause, ChatResponse reply) : ChatClientStub
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            clock.Advance(TimeSpan.FromSeconds(pause));
            return Task.FromResult(reply);
        }
    }

    private static ChatResponseUpdate Words(string text) => new(ChatRole.Assistant, text);

    private static ChatResponseUpdate Counts(long prompt, long answer, long? cached) => new()
    {
        Contents = [new UsageContent(new UsageDetails { InputTokenCount = prompt, OutputTokenCount = answer, CachedInputTokenCount = cached })]
    };

    private static ChatResponseUpdate ToolCall() => new()
    {
        Role = ChatRole.Assistant,
        Contents = [new FunctionCallContent("call-1", "noop", new Dictionary<string, object?>())]
    };

    private static ChatResponse Whole(long? prompt, long? answer, long? cached) => new(new ChatMessage(ChatRole.Assistant, "OK"))
    {
        Usage = prompt is null && answer is null ? null : new UsageDetails { InputTokenCount = prompt, OutputTokenCount = answer, CachedInputTokenCount = cached }
    };

    // What the router does for a step's call: the step's round is carried beside the request while the client below it runs.
    private static IDisposable Carry(StepToolActivity round, string? injection = null) =>
        RunnerCallContext.EnterTelemetry(new RunnerCallContext.Telemetry(true, "standard", false, null, round, injection));

    private static async Task<List<ChatResponseUpdate>> ReadAsync(IChatClient client, IEnumerable<ChatMessage>? messages = null, ChatOptions? options = null)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(messages ?? Question, options))
        {
            updates.Add(update);
        }

        return updates;
    }

    [Fact]
    public async Task A_streamed_answers_time_is_split_at_its_first_word_and_its_cached_tokens_are_counted()
    {
        var round = new StepToolActivity();
        // The empty opening update is not a word: the first word comes at 3.0 s, the token counts at the end.
        IChatClient client = new EngineCallTimingChatClient(
            new StreamingEngine(_clock, (2.0, Words(string.Empty)), (1.0, Words("Hel")), (1.0, Words("lo")), (0.5, Counts(1200, 20, 1100))), _clock);

        using (Carry(round))
        {
            await ReadAsync(client);
        }

        Assert.Equal(1, round.ModelCalls);
        Assert.StartsWith("1 model call: prompt 1200 tokens, 1100 of them from the engine's cache, in 3.0 s (400.0 tokens/s), " +
            "answer 20 tokens in 1.5 s (13.3 tokens/s), model load 0.0 s, total 4.5 s.", round.DescribeModelCalls(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_streamed_answer_with_nothing_from_the_cache_says_nothing_about_a_cache()
    {
        var round = new StepToolActivity();
        IChatClient client = new EngineCallTimingChatClient(new StreamingEngine(_clock, (1.0, Words("Hi")), (1.0, Counts(30, 2, 0))), _clock);

        using (Carry(round))
        {
            await ReadAsync(client);
        }

        string line = round.DescribeModelCalls()!;
        Assert.StartsWith("1 model call: prompt 30 tokens in 1.0 s (30.0 tokens/s), answer 2 tokens in 1.0 s (2.0 tokens/s), model load 0.0 s, total 2.0 s.", line, StringComparison.Ordinal);
        Assert.DoesNotContain("cache", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_round_that_only_calls_a_tool_has_its_first_word_at_the_end_of_the_answer()
    {
        var round = new StepToolActivity();
        // The client library hands over a tool call after the token counts, when the answer has ended.
        IChatClient client = new EngineCallTimingChatClient(new StreamingEngine(_clock, (5.0, Counts(40, 9, null)), (0.0, ToolCall())), _clock);

        using (Carry(round))
        {
            await ReadAsync(client);
        }

        Assert.StartsWith("1 model call: prompt 40 tokens in 5.0 s (8.0 tokens/s), answer 9 tokens in 0.0 s (no time reported), model load 0.0 s, total 5.0 s.",
            round.DescribeModelCalls(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_whole_answer_is_timed_as_one_call_with_no_split()
    {
        var round = new StepToolActivity();
        IChatClient client = new EngineCallTimingChatClient(new WholeEngine(_clock, 2.5, Whole(30, 2, 25)), _clock);

        using (Carry(round))
        {
            await client.GetResponseAsync(Question);
        }

        Assert.StartsWith("1 model call: prompt 30 tokens, 25 of them from the engine's cache, in 0.0 s (no time reported), " +
            "answer 2 tokens in 0.0 s (no time reported), model load 0.0 s, total 2.5 s.", round.DescribeModelCalls(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_calls_of_a_round_are_added_up_with_their_cached_tokens()
    {
        var round = new StepToolActivity();
        IChatClient first = new EngineCallTimingChatClient(new StreamingEngine(_clock, (1.0, Words("a")), (1.0, Counts(100, 10, 90))), _clock);
        IChatClient second = new EngineCallTimingChatClient(new StreamingEngine(_clock, (1.0, Words("b")), (1.0, Counts(200, 10, 190))), _clock);

        using (Carry(round))
        {
            await ReadAsync(first);
            await ReadAsync(second);
        }

        Assert.StartsWith("2 model calls: prompt 300 tokens, 280 of them from the engine's cache, in 2.0 s (150.0 tokens/s), " +
            "answer 20 tokens in 2.0 s (10.0 tokens/s), model load 0.0 s, total 4.0 s.", round.DescribeModelCalls(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reply_without_token_counts_leaves_the_rounds_log_line_as_it_was()
    {
        var round = new StepToolActivity();
        var streamed = new EngineCallTimingChatClient(new StreamingEngine(_clock, (1.0, Words("Hel")), (1.0, Words("lo"))), _clock);
        var whole = new EngineCallTimingChatClient(new WholeEngine(_clock, 1.0, Whole(null, null, null)), _clock);

        using (Carry(round))
        {
            List<ChatResponseUpdate> updates = await ReadAsync(streamed);
            Assert.Equal("Hello", string.Concat(updates.Select(update => update.Text)));
            Assert.Equal("OK", (await whole.GetResponseAsync(Question)).Text);
        }

        Assert.Equal(0, round.ModelCalls);
        Assert.Null(round.DescribeModelCalls());
    }

    [Fact]
    public async Task An_answer_that_fails_half_way_records_no_call()
    {
        var round = new StepToolActivity();
        IChatClient client = new EngineCallTimingChatClient(
            new StreamingEngine(_clock, (1.0, Words("Hel")), (1.0, Counts(30, 2, 25))) { Failure = new IOException("The connection was reset.") }, _clock);

        using (Carry(round))
        {
            await Assert.ThrowsAsync<IOException>(() => ReadAsync(client));
        }

        Assert.Equal(0, round.ModelCalls);
    }

    [Fact]
    public async Task A_call_from_outside_a_plan_round_passes_through_unchanged()
    {
        IChatClient client = new EngineCallTimingChatClient(new StreamingEngine(_clock, (1.0, Words("Hi")), (1.0, Counts(30, 2, 25))), _clock);

        List<ChatResponseUpdate> updates = await ReadAsync(client);
        Assert.Equal(2, updates.Count);
        Assert.Equal("Hi", updates[0].Text);

        // A call the router carried no round for (a chat answer, a routing question) is the same.
        using (RunnerCallContext.EnterTelemetry(new RunnerCallContext.Telemetry(true, "standard", false, null)))
        {
            Assert.Equal(2, (await ReadAsync(new EngineCallTimingChatClient(new StreamingEngine(_clock, (1.0, Words("Hi")), (1.0, Counts(30, 2, 25))), _clock))).Count);
        }
    }

    [Fact]
    public async Task A_junie_round_records_the_start_of_its_prompts_as_hashes_and_never_the_text()
    {
        var round = new StepToolActivity();
        IChatClient client = new EngineCallTimingChatClient(new StreamingEngine(_clock, (1.0, Words("Hi")), (1.0, Counts(30, 2, 25))), _clock);
        var options = new ChatOptions { Instructions = "SECRET-INSTRUCTIONS", Tools = [AIFunctionFactory.Create(string () => "ok", "read_file", "A tool.")] };
        ChatMessage[] messages = [new(ChatRole.System, "SECRET-CONTEXT-BLOCK"), new(ChatRole.User, "SECRET-QUESTION")];

        using (Carry(round, injection: "SECRET-CONTEXT-BLOCK"))
        {
            await ReadAsync(client, messages, options);
        }

        string line = round.DescribeModelCalls()!;
        // The engine has no window setting to send, so there is no num_ctx; the context block is told apart from the other system messages.
        Assert.Matches(@" prefix: tools=[0-9a-f]{8} system=[0-9a-f]{8} context=[0-9a-f]{8} num_ctx=none messages=2$", line);
        Assert.DoesNotContain("SECRET", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_whole_call_also_records_the_start_of_its_prompts()
    {
        var round = new StepToolActivity();
        IChatClient client = new EngineCallTimingChatClient(new WholeEngine(_clock, 1.0, Whole(30, 2, 25)), _clock);

        using (Carry(round))
        {
            await client.GetResponseAsync(Question);
        }

        Assert.Matches(@" prefix: tools=[0-9a-f]{8} system=[0-9a-f]{8} context=none num_ctx=none messages=1$", round.DescribeModelCalls()!);
    }
}
