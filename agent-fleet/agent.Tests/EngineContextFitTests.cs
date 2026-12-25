using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// Checks that a conversation with an OpenAI-style engine is shortened to its context and never sent again unchanged after a refusal, and
/// that its answer has a limit.
/// </summary>
public sealed class EngineContextFitTests
{
    private const int Context = 8192;
    private static readonly string Note = ContextInjection.WrapTail("check 3 failed");

    private static List<ChatMessage> Conversation(int rounds, int charactersPerResult = 3000)
    {
        List<ChatMessage> messages = [new(ChatRole.System, "rules"), new(ChatRole.User, "the task")];
        for (int round = 0; round < rounds; round++)
        {
            messages.Add(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent($"call{round}", "read_file", new Dictionary<string, object?> { ["path"] = $"f{round}.ts" })]));
            messages.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"call{round}", new string('x', charactersPerResult))]));
        }

        messages.Add(new ChatMessage(ChatRole.User, Note));
        return messages;
    }

    private static IChatClient Client(Server server, string api = NodeApi.Strata, int contextLength = Context, bool contextIsSet = false) => OllamaNodeClient.Create(
        new OllamaNodeConnection(new Uri("http://127.0.0.1:18080/v1"), "m", api, contextLength, TimeSpan.FromSeconds(10), Handler: server,
            ContextIsSet: contextIsSet),
        NullLogger.Instance);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_conversation_longer_than_the_context_is_shortened_before_it_is_sent(bool streaming)
    {
        var server = new Server(Context, charactersPerToken: 2.5);
        using IChatClient client = Client(server);

        await AskAsync(client, Conversation(rounds: 12), streaming);

        JsonArray sent = Assert.Single(server.Accepted);
        Assert.Equal(0, server.Refusals);
        Assert.Equal("rules", (string)sent[0]!["content"]!);
        Assert.Contains("the task", sent[1]!.ToJsonString());
        Assert.Contains("check 3 failed", sent[^1]!.ToJsonString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refused_conversation_is_sent_again_shorter(bool streaming)
    {
        // The server counts more tokens than the fleet estimates, and its context is smaller than the setting says.
        var server = new Server(Context, charactersPerToken: 1.8);
        using IChatClient client = Client(server, contextLength: 16384);

        await AskAsync(client, Conversation(rounds: 9), streaming);

        Assert.Single(server.Accepted);
        Assert.InRange(server.Refusals, 1, 3);

        // What the refusal taught is kept: the next request of that size fits at once.
        int refusals = server.Refusals;
        await AskAsync(client, Conversation(rounds: 9), streaming);
        Assert.Equal(refusals, server.Refusals);
    }

    [Fact]
    public async Task A_conversation_that_cannot_be_made_shorter_fails_after_one_request()
    {
        var server = new Server(contextTokens: 20, charactersPerToken: 2.5);
        using IChatClient client = Client(server);

        Exception failure = await Assert.ThrowsAnyAsync<Exception>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, new string('x', 200))]));

        Assert.Contains("exceeds the context window", failure.Message);
        Assert.Equal(1, server.Refusals);
    }

    [Fact]
    public async Task A_conversation_that_fits_and_one_for_an_engine_whose_context_is_not_set_are_sent_as_they_are()
    {
        List<ChatMessage> small = Conversation(rounds: 2);
        var strata = new Server(Context, charactersPerToken: 2.5);
        using (IChatClient client = Client(strata))
        {
            await client.GetResponseAsync(small);
        }

        Assert.Equal(small.Count, Assert.Single(strata.Accepted).Count);

        List<ChatMessage> large = Conversation(rounds: 12);
        var junie = new Server(contextTokens: 100_000, charactersPerToken: 2.5);
        using (IChatClient client = Client(junie, NodeApi.Junie))
        {
            await client.GetResponseAsync(large);
        }

        Assert.Equal(large.Count, Assert.Single(junie.Accepted).Count);
    }

    [Theory]
    [InlineData(NodeApi.Junie)]
    [InlineData(NodeApi.Magnitude)]
    [InlineData(NodeApi.OpenAi)]
    public async Task Every_engine_whose_context_is_set_gets_a_long_conversation_shortened(string api)
    {
        var server = new Server(Context, charactersPerToken: 2.5);
        using IChatClient client = Client(server, api, contextIsSet: true);

        await client.GetResponseAsync(Conversation(rounds: 12));

        Assert.Equal(0, server.Refusals);
        Assert.Contains("check 3 failed", Assert.Single(server.Accepted)[^1]!.ToJsonString());
    }

    [Theory]
    [InlineData(NodeApi.Strata)]
    [InlineData(NodeApi.Junie)]
    [InlineData(NodeApi.Magnitude)]
    [InlineData(NodeApi.OpenAi)]
    public async Task A_request_without_an_answer_limit_gets_the_fleets_and_a_callers_own_is_kept(string api)
    {
        var server = new Server(contextTokens: 100_000, charactersPerToken: 2.5);
        using IChatClient client = Client(server, api, contextLength: 32768);

        await client.GetResponseAsync(Conversation(rounds: 1));
        await client.GetResponseAsync(Conversation(rounds: 1), new ChatOptions { MaxOutputTokens = 40 });

        Assert.Equal([OllamaNodeClient.MostAnswerTokens, 40], server.AnswerLimits);
    }

    private static async Task AskAsync(IChatClient client, List<ChatMessage> messages, bool streaming)
    {
        if (!streaming)
        {
            await client.GetResponseAsync(messages);
            return;
        }

        await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(messages))
        {
        }
    }

    // Answers like the engine: a request longer than its context is refused with its size, never cut.
    private sealed class Server(int contextTokens, double charactersPerToken) : HttpMessageHandler
    {
        public List<JsonArray> Accepted { get; } = [];

        public int Refusals { get; private set; }

        public List<int?> AnswerLimits { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                return Json("""{"object":"list","data":[{"id":"m","object":"model"}]}""");
            }

            JsonNode body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
            JsonArray messages = body["messages"]!.AsArray();
            int tokens = (int)(messages.Sum(message => message!.ToJsonString().Length) / charactersPerToken);
            if (tokens >= contextTokens)
            {
                Refusals++;
                return Json($$$"""{"error":{"type":"invalid_request_error","message":"request exceeds the context window: prompt ({{{tokens}}} tokens) leaves no room to answer in the context ({{{contextTokens}}}); requests are never truncated"}}""",
                    HttpStatusCode.BadRequest);
            }

            Accepted.Add(messages);
            AnswerLimits.Add((int?)(body["max_completion_tokens"] ?? body["max_tokens"]));
            string usage = $$"""{"prompt_tokens":{{tokens}},"completion_tokens":1,"total_tokens":{{tokens + 1}}}""";
            if ((bool?)body["stream"] != true)
            {
                return Json($$$"""{"id":"1","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"ok"}}],"usage":{{{usage}}} }""");
            }

            string events = """data: {"id":"1","object":"chat.completion.chunk","created":1,"model":"m","choices":[{"index":0,"finish_reason":"stop","delta":{"role":"assistant","content":"ok"}}]}""" +
                "\n\n" + $$$"""data: {"id":"1","object":"chat.completion.chunk","created":1,"model":"m","choices":[],"usage":{{{usage}}} }""" + "\n\ndata: [DONE]\n\n";
            return new HttpResponseMessage { Content = new StringContent(events, Encoding.UTF8, "text/event-stream") };
        }

        private static HttpResponseMessage Json(string text, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }
}
