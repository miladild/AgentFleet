using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>Checks that a request to Strata or Junie Local says which messages the next request will start with, and that no other request is changed.</summary>
public sealed class LastingPrefixHandlerTests
{
    private static readonly string Note = ContextInjection.WrapTail("check 3 failed");

    private static string Body(params (string Role, JsonNode Content)[] messages) => new JsonObject
    {
        ["model"] = "m",
        ["messages"] = new JsonArray([.. messages.Select(m => new JsonObject { ["role"] = m.Role, ["content"] = m.Content })])
    }.ToJsonString();

    [Fact]
    public void The_messages_before_the_closing_note_are_marked_and_the_rest_stays_as_it_is()
    {
        string body = Body(("system", "rules"), ("user", "task"), ("tool", "result"), ("user", Note));

        JsonNode marked = JsonNode.Parse(LastingPrefixHandler.WithPrefix(body)!)!;

        Assert.Equal(3, (int)marked["strata_prefix"]!["messages"]!);
        marked.AsObject().Remove("strata_prefix");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(body), marked));
    }

    [Fact]
    public void A_note_sent_as_a_list_of_parts_is_seen_too()
    {
        string body = Body(("user", "task"), ("user", new JsonArray(new JsonObject { ["type"] = "text", ["text"] = Note })));

        Assert.Equal(1, (int)JsonNode.Parse(LastingPrefixHandler.WithPrefix(body)!)!["strata_prefix"]!["messages"]!);
    }

    [Fact]
    public void A_request_without_the_note_at_its_end_is_not_changed()
    {
        Assert.Null(LastingPrefixHandler.WithPrefix(Body(("system", "rules"), ("user", "task"))));
        Assert.Null(LastingPrefixHandler.WithPrefix(Body(("user", Note), ("assistant", "done"))));
        Assert.Null(LastingPrefixHandler.WithPrefix(Body(("user", "task"), ("tool", Note))));
        Assert.Null(LastingPrefixHandler.WithPrefix(Body(("user", Note))));
        Assert.Null(LastingPrefixHandler.WithPrefix("not json " + ContextInjection.TailHeader));
    }

    [Theory]
    [InlineData(NodeApi.Strata, true)]
    [InlineData(NodeApi.Junie, true)]
    [InlineData(NodeApi.Magnitude, false)]
    [InlineData(NodeApi.OpenAi, false)]
    public async Task Only_a_server_that_keeps_a_marked_prefix_gets_the_mark(string api, bool marked)
    {
        var server = new Recorder();
        using IChatClient client = OllamaNodeClient.Create(
            new OllamaNodeConnection(new Uri("http://127.0.0.1:18080/v1"), "m", api, 8192, TimeSpan.FromSeconds(10), Handler: server),
            NullLogger.Instance);

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "task"), new ChatMessage(ChatRole.User, Note)]);

        Assert.Equal(marked, JsonNode.Parse(server.Body!)!.AsObject().ContainsKey("strata_prefix"));
    }

    private sealed class Recorder : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                return new HttpResponseMessage { Content = new StringContent("""{"object":"list","data":[{"id":"m","object":"model"}]}""") };
            }

            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage
            {
                Content = new StringContent("""{"id":"1","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"finish_reason":"stop","message":{"role":"assistant","content":"ok"}}]}""",
                    System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
