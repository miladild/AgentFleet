using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// The routing question asked beside an engine that needs the graphics card to itself (Junie Local, Magnitude): it goes to the Ollama
/// beside the engine with no graphics layers (num_gpu 0), so the routing model runs on the processor; after each answer the guard
/// reads what the Ollama holds, and a routing model that sits on the card after all is unloaded and not used again. On a hub that is
/// an Ollama itself the question is asked as before. Nothing is asked of a real server.
/// </summary>
public sealed class ProcessorOnlyRoutingTests : IDisposable
{
    private const string RoutingModel = "small-router:latest";

    private const string Chunk =
        "{\"model\":\"t\",\"created_at\":\"2026-01-01T00:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":\"hub\"},\"done\":false}\n";

    private const string Done =
        "{\"model\":\"t\",\"created_at\":\"2026-01-01T00:00:00Z\",\"message\":{\"role\":\"assistant\",\"content\":\"\"},\"done\":true,\"done_reason\":\"stop\"}\n";

    private static readonly ChatMessage[] Question = [new(ChatRole.User, "Which machine takes this?")];

    private readonly ScratchFolder _directory = new("fleet-processor-only-", ScratchTeardown.Tolerant);

    public void Dispose() => _directory.Dispose();

    // The saved config with the hub as its one machine, on the given address and engine, and the monitor that tracks it.
    private (FleetConfig Config, FleetNodeDefinition Hub, FleetHealthMonitor Health) HubAt(string url, string? api)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        var store = new FleetConfigStore(configuration);
        store.Save(store.Current with
        {
            TriageModel = RoutingModel,
            Nodes = [new("hub", url, "local-model-a", "hub", "heavy", Fallback: true, Api: api)]
        });
        FleetOptions options = FleetOptions.Load(configuration, store);
        return (store.Current, options.GetNode("hub"), new FleetHealthMonitor(options, TestHttpClientFactory.Shared(new HealthyNodeHandler())));
    }

    // A stand-in for the Ollama the question goes to: it answers the model-info question and then the chat, and keeps what it was sent.
    private static ReplyHandler Ollama() =>
        new(request => request.RequestUri!.AbsolutePath.EndsWith("api/show", StringComparison.Ordinal)
            ? ReplyHandler.Response("{}")
            : ReplyHandler.Response(Chunk + Done, "application/x-ndjson"), recordBodies: true);

    private static IChatClient TriageOn((FleetConfig Config, FleetNodeDefinition Hub, FleetHealthMonitor Health) hub, ReplyHandler ollama, FakeCardOllama? card)
    {
        OllamaNodeConnection connection = FleetRouterBuilder.TriageConnection(hub.Config, hub.Hub, TimeSpan.FromSeconds(30), card?.Guard());
        return FleetRouterBuilder.TriageClient(connection with { Handler = ollama }, hub.Hub, hub.Health, NullLoggerFactory.Instance);
    }

    private static JsonElement ChatBody(ReplyHandler ollama)
    {
        int at = ollama.Requests.FindIndex(uri => uri!.AbsolutePath == "/api/chat");
        Assert.True(at >= 0, "The question did not reach the Ollama's chat.");
        return JsonDocument.Parse(ollama.Bodies[at]).RootElement;
    }

    private static async Task ReadAsync(IChatClient client)
    {
        await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(Question))
        {
        }
    }

    // ---- what is asked ----

    [Theory]
    [InlineData("http://worker-a.example.test:19239/v1", "junie")]
    [InlineData("http://worker-a.example.test:10100/inference/v1", "magnitude")]
    public async Task The_routing_question_beside_a_one_model_hub_asks_ollama_for_no_graphics_layers(string url, string api)
    {
        var hub = HubAt(url, api);
        ReplyHandler ollama = Ollama();

        await TriageOn(hub, ollama, card: null).GetResponseAsync(Question);

        JsonElement options = ChatBody(ollama).GetProperty("options");
        Assert.Equal(0, options.GetProperty("num_gpu").GetInt32());
        Assert.Equal(OllamaNodeClient.TriageContextLength, options.GetProperty("num_ctx").GetInt32());
    }

    [Fact]
    public async Task The_routing_question_on_an_ollama_hub_is_asked_as_before_with_no_such_option()
    {
        var hub = HubAt("http://worker-a.example.test:11434/v1", api: null);
        ReplyHandler ollama = Ollama();

        await TriageOn(hub, ollama, new FakeCardOllama()).GetResponseAsync(Question);

        Assert.False(ChatBody(ollama).GetProperty("options").TryGetProperty("num_gpu", out _));
    }

    [Fact]
    public void Only_the_connection_beside_a_one_model_engine_is_set_to_stay_on_the_processor()
    {
        var junie = HubAt("http://worker-a.example.test:19239/v1", "junie");
        var ollama = HubAt("http://worker-a.example.test:11434/v1", api: null);
        GraphicsCardGuard guard = new FakeCardOllama().Guard();

        OllamaNodeConnection beside = FleetRouterBuilder.TriageConnection(junie.Config, junie.Hub, TimeSpan.FromSeconds(30), guard);
        OllamaNodeConnection own = FleetRouterBuilder.TriageConnection(ollama.Config, ollama.Hub, TimeSpan.FromSeconds(30), guard);

        Assert.True(beside.ProcessorOnly);
        Assert.Same(guard, beside.CardGuard);
        Assert.False(own.ProcessorOnly);
        // It carries the guard too, which acts only when a Strata server is on the same computer (see StrataCardGuardTests).
        Assert.Same(guard, own.CardGuard);
    }

    [Fact]
    public async Task A_request_that_sets_its_own_graphics_layers_is_still_kept_on_the_processor()
    {
        var handler = ReplyHandler.Fixed("{}");
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://node:11434/") };
        var inner = new OptionsSpy();
        var client = new ContextSizeChatClient(inner, http, NullLogger.Instance, new ContextSizeSettings("m", 8192, ProcessorOnly: true));

        await client.GetResponseAsync(Question, new ChatOptions { AdditionalProperties = new AdditionalPropertiesDictionary { ["num_gpu"] = 20 } });

        Assert.Equal(0, inner.Seen!.AdditionalProperties!["num_gpu"]);
    }

    [Fact]
    public async Task A_model_that_is_not_set_to_stay_on_the_processor_gets_no_graphics_option_from_the_sizing_layer()
    {
        var http = new HttpClient(ReplyHandler.Fixed("{}")) { BaseAddress = new Uri("http://node:11434/") };
        var inner = new OptionsSpy();
        var client = new ContextSizeChatClient(inner, http, NullLogger.Instance, new ContextSizeSettings("m", 8192));

        await client.GetResponseAsync(Question);

        Assert.False(inner.Seen!.AdditionalProperties!.ContainsKey("num_gpu"));
    }

    // The inner client of the sizing layer: it keeps the options it was given.
    private sealed class OptionsSpy : ChatClientStub
    {
        public ChatOptions? Seen { get; private set; }

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Seen = options;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }
    }

    // ---- what is checked after the answer ----

    [Fact]
    public async Task A_routing_model_that_stays_on_the_processor_costs_one_read_per_answer_and_is_used_again()
    {
        var hub = HubAt("http://worker-a.example.test:19239/v1", "junie");
        var card = new FakeCardOllama();
        card.Loaded.Add((RoutingModel, 0));
        ReplyHandler ollama = Ollama();
        IChatClient client = TriageOn(hub, ollama, card);

        ChatResponse first = await client.GetResponseAsync(Question);
        ChatResponse second = await client.GetResponseAsync(Question);

        Assert.Equal("hub", first.Text);
        Assert.Equal("hub", second.Text);
        Assert.Equal(2, card.Reads);
        Assert.Empty(card.Unloads);
        Assert.Equal(2, ollama.Requests.Count(uri => uri!.AbsolutePath == "/api/chat"));
    }

    [Fact]
    public async Task A_routing_model_found_on_the_graphics_card_is_unloaded_and_the_next_question_is_refused()
    {
        var hub = HubAt("http://worker-a.example.test:19239/v1", "junie");
        var card = new FakeCardOllama();
        card.Loaded.Add((RoutingModel, 2 * FakeCardOllama.Gigabyte));
        ReplyHandler ollama = Ollama();
        IChatClient client = TriageOn(hub, ollama, card);

        ChatResponse first = await client.GetResponseAsync(Question);
        Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => client.GetResponseAsync(Question));

        Assert.Equal("hub", first.Text);
        Assert.Equal([$"{RoutingModel} keep_alive 0"], card.Unloads);
        Assert.Contains("graphics memory", refused.Message, StringComparison.Ordinal);
        Assert.Contains("processor alone", refused.Message, StringComparison.Ordinal);
        Assert.Equal(1, ollama.Requests.Count(uri => uri!.AbsolutePath == "/api/chat"));
    }

    [Fact]
    public async Task A_routing_model_found_on_the_card_is_caught_after_a_streamed_answer_too()
    {
        var hub = HubAt("http://worker-a.example.test:19239/v1", "junie");
        var card = new FakeCardOllama();
        card.Loaded.Add((RoutingModel, 2 * FakeCardOllama.Gigabyte));
        IChatClient client = TriageOn(hub, Ollama(), card);

        await ReadAsync(client);

        Assert.Equal([$"{RoutingModel} keep_alive 0"], card.Unloads);
        await Assert.ThrowsAnyAsync<Exception>(() => ReadAsync(client));
    }

    [Fact]
    public async Task Another_model_found_on_the_card_is_unloaded_but_the_routing_model_goes_on()
    {
        var hub = HubAt("http://worker-a.example.test:19239/v1", "junie");
        var card = new FakeCardOllama();
        card.Loaded.Add(("other-model:latest", 3 * FakeCardOllama.Gigabyte));
        IChatClient client = TriageOn(hub, Ollama(), card);

        ChatResponse first = await client.GetResponseAsync(Question);
        ChatResponse second = await client.GetResponseAsync(Question);

        Assert.Equal("hub", first.Text);
        Assert.Equal("hub", second.Text);
        Assert.Equal(["other-model:latest keep_alive 0"], card.Unloads);
    }

    [Fact]
    public async Task A_model_on_the_card_that_will_not_leave_stops_the_routing_model_and_says_why()
    {
        var hub = HubAt("http://worker-a.example.test:19239/v1", "junie");
        var card = new FakeCardOllama { WillUnload = false };
        card.Loaded.Add((RoutingModel, 2 * FakeCardOllama.Gigabyte));
        IChatClient client = TriageOn(hub, Ollama(), card);

        await client.GetResponseAsync(Question);
        Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => client.GetResponseAsync(Question));

        Assert.Contains("could not be kept off the graphics card", refused.Message, StringComparison.Ordinal);
        Assert.Contains(RoutingModel, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_ollama_that_is_not_running_when_the_answer_is_checked_does_not_stop_the_routing_model()
    {
        var hub = HubAt("http://worker-a.example.test:19239/v1", "junie");
        var card = new FakeCardOllama { Unreachable = true };
        IChatClient client = TriageOn(hub, Ollama(), card);

        ChatResponse first = await client.GetResponseAsync(Question);
        ChatResponse second = await client.GetResponseAsync(Question);

        Assert.Equal("hub", first.Text);
        Assert.Equal("hub", second.Text);
    }
}
