using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using OllamaSharp;

namespace AgentFleet.Tests;

/// <summary>
/// The timings line of a round also says how alike the starts of its prompts were: hashes of the tool list, the system messages and
/// the injected context, the window size and the message count. These tests drive a real routing chain (router, window sizing,
/// Ollama client over a fake server) and read what the round's line says.
/// </summary>
public sealed class ModelTimingsPrefixTests : ContextTestBase
{
    private const string Chunk =
        "{\"model\":\"m\",\"created_at\":\"2026-01-01T00:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":\"hi\"},\"done\":false}\n";

    private const string Done =
        "{\"model\":\"m\",\"created_at\":\"2026-01-01T00:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\"," +
        "\"total_duration\":5000000000,\"load_duration\":1000000000,\"prompt_eval_count\":1200,\"prompt_eval_duration\":3000000000,\"eval_count\":20,\"eval_duration\":800000000}\n";

    private const string SecretText = "ZEBRA-PROMPT-TEXT-7731";
    private const string SecretInstructions = "QUOKKA-INSTRUCTIONS-5520";
    private const string SecretDecision = "NARWHAL-DECISION-9042";

    private sealed class OllamaHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("api/show", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Chunk + Done, Encoding.UTF8, "application/x-ndjson") });
    }

    // The node as a live one is built: window sizing over the Ollama client.
    private FleetRoutingChatClient NewRouter()
    {
        var http = new HttpClient(new OllamaHandler()) { BaseAddress = new Uri("http://node:11434/") };
        IChatClient node = new ToolCallRescueChatClient(
            new ContextSizeChatClient(new OllamaApiClient(http, "m"), http, NullLogger.Instance, new ContextSizeSettings("m", 32768)), NullLogger.Instance);
        return RouterRig.Build(Root, "fleet.config.json", [node], mode: null, Journal).Router;
    }

    private static ChatOptions StepOptions(StepToolActivity activity, params string[] toolNames) => new()
    {
        Instructions = SecretInstructions,
        Tools = [.. toolNames.Select(name => (AITool)AIFunctionFactory.Create(string () => "ok", name, "A tool."))],
        AdditionalProperties = new AdditionalPropertiesDictionary
        {
            [FleetRoutingChatClient.RunnerTierKey] = "standard",
            [StepToolActivity.Key] = activity
        }
    };

    private async Task<string> OneCallAsync(FleetRoutingChatClient router, StepToolActivity activity, string[] tools, string question = SecretText)
    {
        await foreach (ChatResponseUpdate _ in router.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, question)], StepOptions(activity, tools)))
        {
        }

        return activity.DescribeModelCalls()!;
    }

    private static string Field(string line, string name) => Regex.Match(line, name + @"=(\S+)").Groups[1].Value;

    [Fact]
    public async Task The_timings_line_keeps_its_text_and_appends_the_prefix_clause()
    {
        using IDisposable scope = Scope(NewContextId());

        string line = await OneCallAsync(NewRouter(), new StepToolActivity(), ["read_file", "write_file"]);

        Assert.StartsWith("1 model call: prompt 1200 tokens in 3.0 s", line, StringComparison.Ordinal);
        Assert.Matches(@"total 5\.0 s\. prefix: tools=[0-9a-f]{8} system=[0-9a-f]{8} context=(none|[0-9a-f]{8}) num_ctx=\d+ messages=\d+$", line);
    }

    [Fact]
    public async Task Two_calls_with_the_same_start_have_the_same_hashes()
    {
        using IDisposable scope = Scope(NewContextId());
        FleetRoutingChatClient router = NewRouter();

        string first = await OneCallAsync(router, new StepToolActivity(), ["read_file", "write_file"]);
        string second = await OneCallAsync(router, new StepToolActivity(), ["read_file", "write_file"]);

        foreach (string name in new[] { "tools", "system", "context", "num_ctx", "messages" })
        {
            Assert.Equal(Field(first, name), Field(second, name));
        }
    }

    [Fact]
    public async Task A_different_tool_order_changes_only_the_tool_hash()
    {
        using IDisposable scope = Scope(NewContextId());
        FleetRoutingChatClient router = NewRouter();

        string first = await OneCallAsync(router, new StepToolActivity(), ["read_file", "write_file"]);
        string second = await OneCallAsync(router, new StepToolActivity(), ["write_file", "read_file"]);

        Assert.NotEqual(Field(first, "tools"), Field(second, "tools"));
        Assert.Equal(Field(first, "system"), Field(second, "system"));
        Assert.Equal(Field(first, "context"), Field(second, "context"));
    }

    [Fact]
    public async Task A_changed_injected_context_changes_only_the_context_hash()
    {
        using IDisposable scope = Scope(NewContextId());
        FleetRoutingChatClient router = NewRouter();
        Journal.RecordDecision("The first pinned fact.", null);

        string first = await OneCallAsync(router, new StepToolActivity(), ["read_file"]);
        Journal.RecordDecision("A second pinned fact.", null);
        string second = await OneCallAsync(router, new StepToolActivity(), ["read_file"]);

        Assert.NotEqual("none", Field(first, "context"));
        Assert.NotEqual(Field(first, "context"), Field(second, "context"));
        Assert.Equal(Field(first, "tools"), Field(second, "tools"));
        Assert.Equal(Field(first, "system"), Field(second, "system"));
        Assert.Equal(Field(first, "num_ctx"), Field(second, "num_ctx"));
    }

    [Fact]
    public async Task Several_calls_of_one_round_are_listed_by_value_with_counts()
    {
        using IDisposable scope = Scope(NewContextId());
        FleetRoutingChatClient router = NewRouter();
        var round = new StepToolActivity();

        await OneCallAsync(router, round, ["read_file"]);
        await OneCallAsync(router, round, ["read_file"]);
        Journal.RecordDecision("A pinned fact.", null);
        string line = await OneCallAsync(router, round, ["read_file"]);

        Assert.StartsWith("3 model calls:", line, StringComparison.Ordinal);
        Assert.Matches(@"tools=[0-9a-f]{8} x3 ", line);
        Assert.Matches(@"context=(none|[0-9a-f]{8}) x2, [0-9a-f]{8} x1 ", line);
    }

    [Fact]
    public async Task No_prompt_text_reaches_the_line()
    {
        using IDisposable scope = Scope(NewContextId());
        Journal.RecordDecision(SecretDecision, null);

        string line = await OneCallAsync(NewRouter(), new StepToolActivity(), ["read_file"]);

        Assert.DoesNotContain(SecretText, line, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretInstructions, line, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretDecision, line, StringComparison.Ordinal);
    }
}
