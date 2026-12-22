using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using OllamaSharp;

namespace AgentFleet.Tests;

/// <summary>
/// The per-round timings reach a plan step's round through the same chain a live step uses: the router takes the step's key off
/// the options before the node sees them, and the node's own wrappers sit between the router and Ollama. A first version recorded
/// them below the router, saw no key there, and a whole run logged no timings.
/// </summary>
public sealed class RoutedModelTimingsTests : ContextTestBase
{
    private const string Chunk =
        "{\"model\":\"m\",\"created_at\":\"2026-01-01T00:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":\"hi\"},\"done\":false}\n";

    private const string Done =
        "{\"model\":\"m\",\"created_at\":\"2026-01-01T00:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\"," +
        "\"total_duration\":5000000000,\"load_duration\":1000000000,\"prompt_eval_count\":1200,\"prompt_eval_duration\":3000000000,\"eval_count\":20,\"eval_duration\":800000000}\n";

    // Some servers put the last words and the totals in one line.
    private const string DoneWithText =
        "{\"model\":\"m\",\"created_at\":\"2026-01-01T00:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":\"hi\"},\"done\":true,\"done_reason\":\"stop\"," +
        "\"total_duration\":5000000000,\"load_duration\":1000000000,\"prompt_eval_count\":1200,\"prompt_eval_duration\":3000000000,\"eval_count\":20,\"eval_duration\":800000000}\n";

    private FleetRoutingChatClient NewRouter(string body = Chunk + Done)
    {
        // The node as a live one is built: a rescue wrapper over the Ollama client.
        IChatClient node = new ToolCallRescueChatClient(
            new OllamaApiClient(new HttpClient(ReplyHandler.Fixed(body, "application/x-ndjson")) { BaseAddress = new Uri("http://node:11434/") }, "m"), NullLogger.Instance);
        return RouterRig.Build(Root, "fleet.config.json", [node], mode: null, Journal).Router;
    }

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
    public async Task A_streamed_call_through_the_router_is_counted_in_the_steps_round(bool withTools)
    {
        var activity = new StepToolActivity();
        using IDisposable scope = Scope(NewContextId());

        await foreach (ChatResponseUpdate _ in NewRouter().GetStreamingResponseAsync(Question, StepOptions(activity, withTools)))
        {
        }

        Assert.Equal(1, activity.ModelCalls);
        Assert.StartsWith("1 model call: prompt 1200 tokens in 3.0 s", activity.DescribeModelCalls(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_ollama_rounds_log_line_does_not_change_and_says_nothing_about_a_cache()
    {
        var activity = new StepToolActivity();
        using IDisposable scope = Scope(NewContextId());

        await foreach (ChatResponseUpdate _ in NewRouter().GetStreamingResponseAsync(Question, StepOptions(activity, withTools: false)))
        {
        }

        Assert.Equal("1 model call: prompt 1200 tokens in 3.0 s (400.0 tokens/s), answer 20 tokens in 0.8 s (25.0 tokens/s), model load 1.0 s, total 5.0 s.",
            activity.DescribeModelCalls());
    }

    [Fact]
    public async Task A_last_line_that_carries_both_words_and_totals_is_still_counted_when_the_tool_rescue_holds_text_back()
    {
        var activity = new StepToolActivity();
        using IDisposable scope = Scope(NewContextId());

        await foreach (ChatResponseUpdate _ in NewRouter(DoneWithText).GetStreamingResponseAsync(Question, StepOptions(activity, withTools: true)))
        {
        }

        Assert.Equal(1, activity.ModelCalls);
    }

    [Fact]
    public async Task A_whole_call_through_the_router_is_counted_in_the_steps_round()
    {
        var activity = new StepToolActivity();
        using IDisposable scope = Scope(NewContextId());

        await NewRouter().GetResponseAsync(Question, StepOptions(activity, withTools: true));

        Assert.Equal(1, activity.ModelCalls);
    }

    [Fact]
    public async Task A_call_without_a_step_round_is_not_counted_and_does_not_fail()
    {
        using IDisposable scope = Scope(NewContextId());

        await foreach (ChatResponseUpdate _ in NewRouter().GetStreamingResponseAsync(Question,
                           new ChatOptions { AdditionalProperties = new AdditionalPropertiesDictionary { [FleetRoutingChatClient.RunnerTierKey] = "standard" } }))
        {
        }
    }
}
