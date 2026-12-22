using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// A machine whose models run on a Magnitude server: its address, its model list (by Magnitude's id or the Ollama name), its
/// health check (no routine question that would load a large model), thinking turned off with reasoning effort "none", and the
/// fleet features that need Ollama's own API leaving it out.
/// </summary>
public sealed class MagnitudeNodeTests : IDisposable
{
    private const string Cyber = "qwen4-cyber:35b-a3b-q4_K_M";
    private const string CyberId = "local:qwen4-35b-a3b-cyber-q4_k_m:1ba5035606ad";

    private static readonly string ModelList = JsonSerializer.Serialize(new
    {
        @object = "list",
        data = new[]
        {
            new { id = CyberId, name = Cyber, context_length = 32768 },
            new { id = "local:qwen4-35b-a3b-q4_k_m:7a4c23ce37d6", name = "qwen4:35b-a3b-q4_K_M", context_length = 1048576 }
        }
    });

    private const string Completion = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}";

    private readonly ScratchFolder _directory = new("fleet-magnitude-", ScratchTeardown.Tolerant);

    public void Dispose() => _directory.Dispose();

    private FleetConfigStore ConfigStore()
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        return new FleetConfigStore(configuration);
    }

    private static FleetNodeConfig Hub => new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);

    private (FleetHealthMonitor Monitor, RecordingOllama Server) Monitor(string model, string list, HttpMessageHandler? instead = null)
    {
        FleetConfigStore store = ConfigStore();
        store.Save(store.Current with
        {
            Nodes = [Hub, new("fast", "http://worker-a.example.test:10100/inference/v1", model, "worker", "standard", Api: "magnitude")]
        });
        var options = FleetOptions.Load(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json")
        }).Build(), store);
        var server = new RecordingOllama
        {
            Replies =
            {
                ["/inference/v1/models"] = list,
                ["/inference/v1/chat/completions"] = Completion,
                ["/api/tags"] = "{\"models\":[{\"name\":\"m:latest\"}]}"
            }
        };
        return (new FleetHealthMonitor(options, TestHttpClientFactory.Shared(instead ?? server)), server);
    }

    [Theory]
    [InlineData("http://worker-a.example.test:10100", "http://worker-a.example.test:10100/inference/v1")]
    [InlineData("http://worker-a.example.test:10100/v1", "http://worker-a.example.test:10100/inference/v1")]
    [InlineData("http://worker-a.example.test:10100/inference/v1", "http://worker-a.example.test:10100/inference/v1")]
    public void A_magnitude_address_is_saved_with_its_inference_path(string written, string saved)
    {
        FleetConfigStore store = ConfigStore();

        FleetConfig config = store.Save(store.Current with { Nodes = [Hub, new("fast", written, Cyber, "worker", Api: " Magnitude ")] });

        FleetNodeConfig node = config.Nodes.Single(entry => entry.Name == "fast");
        Assert.Equal("magnitude", node.Api);
        Assert.Equal(saved, node.Url);
    }

    [Fact]
    public void The_inference_path_belongs_to_magnitude_only_and_an_unknown_api_is_refused()
    {
        FleetConfigStore store = ConfigStore();

        InvalidOperationException wrongPath = Assert.Throws<InvalidOperationException>(() =>
            store.Save(store.Current with { Nodes = [Hub, new("fast", "http://w.example.test:10100/inference/v1", "m", "worker")] }));
        Assert.Contains("/v1", wrongPath.Message);

        InvalidOperationException wrongApi = Assert.Throws<InvalidOperationException>(() =>
            store.Save(store.Current with { Nodes = [Hub, new("fast", "http://w.example.test/v1", "m", "worker", Api: "vllm")] }));
        Assert.Contains("magnitude", wrongApi.Message);
    }

    [Fact]
    public void The_node_keeps_its_inference_path_and_knows_its_model_list()
    {
        FleetConfigStore store = ConfigStore();
        store.Save(store.Current with { Nodes = [Hub, new("fast", "http://w.example.test:10100/inference/v1", Cyber, "worker", Api: "magnitude")] });
        var options = FleetOptions.Load(new ConfigurationBuilder().Build(), store);

        FleetNodeDefinition node = options.GetNode("fast");

        Assert.Equal("http://w.example.test:10100/inference/v1", node.OpenAiEndpoint.ToString().TrimEnd('/'));
        Assert.Equal("http://w.example.test:10100/inference/v1/models", node.ModelsEndpoint.ToString());
        Assert.True(node.IsMagnitude);
        Assert.True(node.SpeaksOpenAi);
        Assert.False(node.IsOllama);
    }

    [Theory]
    [InlineData(Cyber)]
    [InlineData(CyberId)]
    public async Task A_listed_model_is_ready_without_a_question_that_would_load_it(string model)
    {
        (FleetHealthMonitor monitor, RecordingOllama server) = Monitor(model, ModelList);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Contains("/inference/v1/models", server.Paths);
        Assert.DoesNotContain(server.Paths, path => path.EndsWith("/chat/completions", StringComparison.Ordinal) || path.StartsWith("/api/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_model_magnitude_does_not_list_is_missing()
    {
        (FleetHealthMonitor monitor, _) = Monitor("other:7b", ModelList);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.False(snapshot.Ready);
        Assert.Equal("model_missing", snapshot.Failure);
    }

    // With nothing loaded Magnitude loads a model only by its own id, so the question names the model by the id the server lists,
    // however the node's setting spells it.
    [Theory]
    [InlineData(Cyber)]
    [InlineData(CyberId)]
    public async Task A_forced_probe_asks_with_thinking_off_and_by_the_id_the_server_lists(string configured)
    {
        (FleetHealthMonitor monitor, RecordingOllama server) = Monitor(configured, ModelList);

        Assert.True((await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true)).Ready);

        RecordingOllama.Request question = Assert.Single(server.Requests, request => request.Path == "/inference/v1/chat/completions");
        JsonElement body = JsonDocument.Parse(question.Body).RootElement;
        Assert.Equal("none", body.GetProperty("reasoning_effort").GetString());
        Assert.Equal(CyberId, body.GetProperty("model").GetString());
    }

    [Fact]
    public async Task An_answer_that_is_only_thinking_still_counts_as_an_answer()
    {
        (FleetHealthMonitor monitor, RecordingOllama server) = Monitor(Cyber, ModelList);
        server.Replies["/inference/v1/chat/completions"] =
            "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":null,\"reasoning_content\":\"The user\"}}]}";

        Assert.True((await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true)).Ready);
    }

    [Fact]
    public async Task A_magnitude_server_that_is_still_starting_is_not_ready()
    {
        (FleetHealthMonitor monitor, _) = Monitor(Cyber, ModelList, new Starting());

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.False(snapshot.Ready);
        Assert.Equal("http_error", snapshot.Failure);
    }

    [Theory]
    [InlineData(NodeThinking.Off, "magnitude", "none")]
    [InlineData(NodeThinking.Model, "magnitude", null)]
    [InlineData(NodeThinking.Off, "openai", null)]
    public async Task The_chat_client_turns_thinking_off_only_on_magnitude_when_the_node_says_off(string thinking, string api, string? expected)
    {
        string path = api == "magnitude" ? "/inference/v1/chat/completions" : "/v1/chat/completions";
        var server = new RecordingOllama { Replies = { [path] = Completion } };
        string address = api == "magnitude" ? "http://w.example.test:10100/inference/v1" : "http://w.example.test:11434/v1";
        IChatClient client = OllamaNodeClient.Create(
            new OllamaNodeConnection(new Uri(address), Cyber, api, 32768, TimeSpan.FromSeconds(30), thinking, server), NullLogger.Instance);

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "write the file")]);

        JsonElement body = JsonDocument.Parse(Assert.Single(server.Requests, request => request.Path == path).Body).RootElement;
        string? sent = body.TryGetProperty("reasoning_effort", out JsonElement effort) ? effort.GetString() : null;
        Assert.Equal(expected, sent);
    }

    [Fact]
    public void A_reasoning_choice_the_caller_made_is_kept()
    {
        var chosen = new ChatOptions { Reasoning = new ReasoningOptions { Effort = ReasoningEffort.High } };

        ChatOptions sent = ReasoningOffChatClient.WithThinkingOff(chosen);

        Assert.Same(chosen.Reasoning?.GetType(), sent.Reasoning?.GetType());
        Assert.Null(sent.RawRepresentationFactory);
    }

    [Fact]
    public void Machines_on_magnitude_are_left_out_of_fit_measurements_and_the_model_lab()
    {
        var node = new FleetNodeDefinition("fast", new Uri("http://w.example.test:10100/inference/v1"), Cyber, "worker", FleetTiers.Standard, false, false, Api: "magnitude");

        Assert.False(node.IsOllama);
        Assert.True(NodeApi.SpeaksOpenAi("magnitude"));
        Assert.True(NodeApi.IsOllama(null));
        Assert.True(NodeApi.IsOllama("ollama"));
        Assert.False(NodeApi.SpeaksOpenAi(null));
    }

    [Fact]
    public async Task The_config_panel_lists_magnitude_models_by_the_names_a_node_can_use()
    {
        var server = new RecordingOllama { Replies = { ["/inference/v1/models"] = ModelList } };

        IResult result = await ConfigEndpoints.InstalledModelsResultAsync(
            new Uri("http://w.example.test:10100/inference/v1"), TestHttpClientFactory.Shared(server), CancellationToken.None);

        string json = JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Contains(Cyber, json, StringComparison.Ordinal);
        Assert.Equal(["/inference/v1/models"], server.Paths);
    }

    [Fact]
    public void Triage_on_a_magnitude_fallback_goes_to_the_ollama_beside_it()
    {
        FleetConfigStore store = ConfigStore();
        var magnitudeHub = new FleetNodeDefinition("hub", new Uri("http://127.0.0.1:10100/inference/v1"), Cyber, "hub", FleetTiers.Heavy, false, true, Api: "magnitude");
        var ollamaHub = magnitudeHub with { OpenAiEndpoint = new Uri("http://127.0.0.1:11434/v1"), Api = null };

        OllamaNodeConnection onMagnitude = FleetRouterBuilder.TriageConnection(store.Current, magnitudeHub, TimeSpan.FromSeconds(30));
        OllamaNodeConnection onOllama = FleetRouterBuilder.TriageConnection(store.Current, ollamaHub, TimeSpan.FromSeconds(30));

        Assert.Equal("http://127.0.0.1:11434/v1", onMagnitude.OpenAiEndpoint.ToString().TrimEnd('/'));
        Assert.Null(onMagnitude.Api);
        Assert.Equal(store.Current.TriageModel, onMagnitude.Model);
        Assert.Equal(ollamaHub.OpenAiEndpoint, onOllama.OpenAiEndpoint);
    }

    [Fact]
    public void A_model_matches_by_id_or_by_name_and_a_bare_name_means_latest()
    {
        var entry = new EngineModels.Entry(CyberId, Cyber, 32768);

        Assert.True(EngineModels.Matches(entry, Cyber));
        Assert.True(EngineModels.Matches(entry, CyberId));
        Assert.True(EngineModels.Matches(new EngineModels.Entry("x", "plain:latest", null), "plain"));
        Assert.False(EngineModels.Matches(entry, "qwen4:35b-a3b-q4_K_M"));
    }

    // Answers 404 to everything, as Magnitude does while it starts.
    private sealed class Starting : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(TestDoubles.JsonReply("{}", System.Net.HttpStatusCode.NotFound));
    }
}
