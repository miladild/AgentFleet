using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// The routing question is asked on the fallback machine (the hub). On a hub that holds one model (Junie Local, Magnitude) it goes to
/// the Ollama beside it, so that the working model stays loaded; what that Ollama answers is no news about the engine the hub's model
/// runs on, and it must not mark the hub answered or failed. On a hub that is an Ollama itself, the answer is about that hub as before.
/// Nothing is asked of a real server: the Ollama is a stand-in, and the monitor is never asked to probe.
/// </summary>
public sealed class TriageHealthTests : IDisposable
{
    private readonly ScratchFolder _directory = new("fleet-triage-health-", ScratchTeardown.Tolerant);

    public void Dispose() => _directory.Dispose();

    private const string Chunk =
        "{\"model\":\"t\",\"created_at\":\"2026-01-01T00:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":\"hub\"},\"done\":false}\n";

    private const string Done =
        "{\"model\":\"t\",\"created_at\":\"2026-01-01T00:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\"}\n";

    private static readonly ChatMessage[] Question = [new(ChatRole.User, "Which machine takes this?")];

    // The saved config with the hub as its one machine, on the given address and engine, and the monitor that tracks it.
    private (FleetConfig Config, FleetNodeDefinition Hub, FleetHealthMonitor Health) HubAt(string url, string? api)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        var store = new FleetConfigStore(configuration);
        store.Save(store.Current with { Nodes = [new("hub", url, "local-model-a", "hub", "heavy", Fallback: true, Api: api)] });
        FleetOptions options = FleetOptions.Load(configuration, store);
        return (store.Current, options.GetNode("hub"), new FleetHealthMonitor(options, TestHttpClientFactory.Shared(new HealthyNodeHandler())));
    }

    // A stand-in for an Ollama server: it answers the model-info question and then the chat with the given lines.
    private static ReplyHandler Ollama(string chat) =>
        new(request => request.RequestUri!.AbsolutePath.EndsWith("api/show", StringComparison.Ordinal)
            ? ReplyHandler.Response("{}")
            : ReplyHandler.Response(chat, "application/x-ndjson"));

    private static IChatClient TriageOn((FleetConfig Config, FleetNodeDefinition Hub, FleetHealthMonitor Health) hub, ReplyHandler ollama) =>
        FleetRouterBuilder.TriageClient(
            FleetRouterBuilder.TriageConnection(hub.Config, hub.Hub, TimeSpan.FromSeconds(30)) with { Handler = ollama }, hub.Hub, hub.Health, NullLoggerFactory.Instance);

    private static async Task ReadAsync(IChatClient client)
    {
        await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(Question))
        {
        }
    }

    [Theory]
    [InlineData("http://worker-a.example.test:19239/v1", "junie")]
    [InlineData("http://worker-a.example.test:10100/inference/v1", "magnitude")]
    public async Task A_routing_answer_from_the_ollama_beside_a_one_model_hub_leaves_the_hubs_health_alone(string url, string api)
    {
        var hub = HubAt(url, api);
        ReplyHandler ollama = Ollama(Chunk + Done);

        ChatResponse answer = await TriageOn(hub, ollama).GetResponseAsync(Question);

        Assert.Equal("hub", answer.Text);
        Assert.Contains(ollama.Requests, uri => uri!.AbsolutePath == "/api/chat" && uri.Port == 11434);
        Assert.DoesNotContain(ollama.Requests, uri => uri!.Port != 11434);
        Assert.False(hub.Health.TryGetCachedNode("hub", out _));
    }

    [Fact]
    public async Task An_empty_routing_stream_from_the_ollama_beside_a_junie_hub_does_not_mark_the_hub_failed()
    {
        var hub = HubAt("http://worker-a.example.test:19239/v1", "junie");

        await ReadAsync(TriageOn(hub, Ollama(string.Empty)));

        Assert.False(hub.Health.TryGetCachedNode("hub", out _));
    }

    [Fact]
    public async Task A_routing_answer_on_an_ollama_hub_still_marks_it_answered()
    {
        var hub = HubAt("http://worker-a.example.test:11434/v1", api: null);

        await TriageOn(hub, Ollama(Chunk + Done)).GetResponseAsync(Question);

        Assert.True(hub.Health.TryGetCachedNode("hub", out NodeHealthSnapshot? snapshot));
        Assert.True(snapshot.Answers);
        Assert.Null(snapshot.Failure);
    }

    [Fact]
    public async Task An_empty_routing_stream_on_an_ollama_hub_still_marks_it_failed()
    {
        var hub = HubAt("http://worker-a.example.test:11434/v1", api: null);

        await ReadAsync(TriageOn(hub, Ollama(string.Empty)));

        Assert.True(hub.Health.TryGetCachedNode("hub", out NodeHealthSnapshot? snapshot));
        Assert.False(snapshot.Answers);
        Assert.Equal("empty_response", snapshot.Failure);
    }
}
