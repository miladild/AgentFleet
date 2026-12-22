using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// The calls of a plan step to a Junie Local machine reach the step's round through the same chain a live step uses: the router
/// carries the round beside the request, and the machine's own client (the one the fleet builds for it, over a stand-in for the gateway)
/// reads the token counts the engine reports, including how many prompt tokens it took from its cache. The streamed request must ask
/// the engine for those counts, which a streamed answer gives only when asked.
/// </summary>
public sealed class JunieCallTimingTests : ContextTestBase
{
    private const string Head = "{\"id\":\"c1\",\"object\":\"chat.completion.chunk\",\"created\":1,\"model\":\"local-model-a\",";

    private static string Event(string json) => "data: " + json + "\n\n";

    private static string Opening() => Event(Head + "\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"\"},\"finish_reason\":null}]}");

    private static string Words(string text, string? finish = null) =>
        Event(Head + "\"choices\":[{\"index\":0,\"delta\":{\"content\":" + JsonSerializer.Serialize(text) + "},\"finish_reason\":" +
            (finish is null ? "null" : JsonSerializer.Serialize(finish)) + "}]}");

    // The last chunk of a streamed answer asked for with include_usage: no choices, only the counts.
    private static string Counts(int prompt, int answer, int cached) =>
        Event(Head + "\"choices\":[],\"usage\":{\"prompt_tokens\":" + prompt + ",\"completion_tokens\":" + answer + ",\"total_tokens\":" + (prompt + answer) +
            ",\"prompt_tokens_details\":{\"cached_tokens\":" + cached + "}}}");

    private static string Streamed(params string[] events) => string.Concat(events) + "data: [DONE]\n\n";

    private static readonly string Hello = Streamed(Opening(), Words("Hel"), Words("lo", "stop"), Counts(30, 5, 25));

    private const string WholeAnswer =
        "{\"id\":\"c3\",\"object\":\"chat.completion\",\"created\":1,\"model\":\"local-model-a\",\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"OK\"}," +
        "\"finish_reason\":\"stop\"}],\"usage\":{\"prompt_tokens\":30,\"completion_tokens\":2,\"total_tokens\":32,\"prompt_tokens_details\":{\"cached_tokens\":25}}}";

    // The stand-in for the gateway: it answers every chat request with a stream of events, or with one whole answer.
    private static FakeJunieGateway StreamingGateway(string events) => new()
    {
        OnChat = (_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(events, Encoding.UTF8, "text/event-stream") })
    };

    private static FakeJunieGateway WholeGateway() => new() { OnChat = (_, _, _) => Task.FromResult(TestDoubles.JsonReply(WholeAnswer)) };

    private static IChatClient JunieClient(FakeJunieGateway gateway) =>
        OllamaNodeClient.Create(
            new OllamaNodeConnection(new Uri(FakeJunieGateway.Address), FakeJunieGateway.Model, "junie", 32768, TimeSpan.FromSeconds(30), NodeThinking.Off, gateway),
            NullLogger.Instance);

    private FleetRoutingChatClient NewRouter(FakeJunieGateway gateway) =>
        RouterRig.Build(Root, "fleet.config.json", [JunieClient(gateway)], mode: null, Journal).Router;

    private static readonly ChatMessage[] Question = [new(ChatRole.User, "hello")];

    private static ChatOptions StepOptions(StepToolActivity activity, bool withTools)
    {
        var options = new ChatOptions
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                [FleetRoutingChatClient.RunnerTierKey] = "standard",
                [StepToolActivity.Key] = activity
            }
        };
        if (withTools)
        {
            options.Tools = [AIFunctionFactory.Create(string () => "ok", "noop", "A tool.")];
        }

        return options;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_junie_rounds_log_line_gives_its_tokens_and_how_many_came_from_the_engines_cache(bool withTools)
    {
        var activity = new StepToolActivity();
        using IDisposable scope = Scope(NewContextId());

        await foreach (ChatResponseUpdate _ in NewRouter(StreamingGateway(Hello)).GetStreamingResponseAsync(Question, StepOptions(activity, withTools)))
        {
        }

        Assert.Equal(1, activity.ModelCalls);
        // The times are measured on the real clock here (tests with a clock of their own check the arithmetic), so they are matched by shape.
        Assert.Matches(
            @"^1 model call: prompt 30 tokens, 25 of them from the engine's cache, in \d+\.\d s \((\d+\.\d tokens/s|no time reported)\), " +
            @"answer 5 tokens in \d+\.\d s \((\d+\.\d tokens/s|no time reported)\), model load 0\.0 s, total \d+\.\d s\. " +
            @"prefix: tools=[0-9a-f]{8} system=[0-9a-f]{8} context=(none|[0-9a-f]{8}) num_ctx=none messages=\d+$",
            activity.DescribeModelCalls()!);
    }

    [Fact]
    public async Task A_whole_call_to_a_junie_machine_is_counted_in_the_steps_round_with_its_cached_tokens()
    {
        var activity = new StepToolActivity();
        using IDisposable scope = Scope(NewContextId());

        await NewRouter(WholeGateway()).GetResponseAsync(Question, StepOptions(activity, withTools: true));

        Assert.Equal(1, activity.ModelCalls);
        Assert.StartsWith("1 model call: prompt 30 tokens, 25 of them from the engine's cache, in 0.0 s (no time reported), answer 2 tokens in 0.0 s (no time reported), model load 0.0 s, total ",
            activity.DescribeModelCalls(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_junie_answer_that_reports_no_token_counts_leaves_the_rounds_log_line_as_it_was()
    {
        var activity = new StepToolActivity();
        using IDisposable scope = Scope(NewContextId());
        FakeJunieGateway gateway = StreamingGateway(Streamed(Opening(), Words("Hel"), Words("lo", "stop")));

        await foreach (ChatResponseUpdate _ in NewRouter(gateway).GetStreamingResponseAsync(Question, StepOptions(activity, withTools: false)))
        {
        }

        Assert.Equal(0, activity.ModelCalls);
        Assert.Null(activity.DescribeModelCalls());
    }

    [Fact]
    public async Task A_junie_call_without_a_step_round_is_not_counted_and_does_not_fail()
    {
        using IDisposable scope = Scope(NewContextId());
        FleetRoutingChatClient router = NewRouter(StreamingGateway(Hello));

        var updates = new List<ChatResponseUpdate>();
        await foreach (ChatResponseUpdate update in router.GetStreamingResponseAsync(Question,
                           new ChatOptions { AdditionalProperties = new AdditionalPropertiesDictionary { [FleetRoutingChatClient.RunnerTierKey] = "standard" } }))
        {
            updates.Add(update);
        }

        Assert.Contains("Hello", string.Concat(updates.Select(update => update.Text)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_streamed_request_to_a_junie_machine_asks_for_the_token_counts_and_they_come_back_with_the_cached_ones()
    {
        FakeJunieGateway gateway = StreamingGateway(Hello);
        UsageDetails? usage = null;

        await foreach (ChatResponseUpdate update in JunieClient(gateway).GetStreamingResponseAsync(Question))
        {
            usage = update.Contents.OfType<UsageContent>().Select(content => content.Details).LastOrDefault() ?? usage;
        }

        // A streamed answer carries its token counts only when the request asks for them (stream_options.include_usage). The client
        // library sets it on every streamed request, so nothing more is added for this machine; this test fails if that ever changes.
        using JsonDocument body = JsonDocument.Parse(Assert.Single(gateway.Questions));
        Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
        Assert.True(body.RootElement.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.NotNull(usage);
        Assert.Equal((30L, 5L, 25L), (usage.InputTokenCount, usage.OutputTokenCount, usage.CachedInputTokenCount));
    }

    [Fact]
    public async Task A_whole_request_to_a_junie_machine_needs_no_streaming_option_to_get_the_token_counts()
    {
        FakeJunieGateway gateway = WholeGateway();

        ChatResponse response = await JunieClient(gateway).GetResponseAsync(Question);

        using JsonDocument body = JsonDocument.Parse(Assert.Single(gateway.Questions));
        Assert.False(body.RootElement.TryGetProperty("stream_options", out _));
        Assert.Equal(25L, response.Usage?.CachedInputTokenCount);
    }
}
