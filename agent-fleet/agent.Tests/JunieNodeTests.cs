using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// A machine whose model runs on Junie Local: its address, the key its gateway asks for (from the setting, or from Junie Local's
/// own settings for an address on this computer only), its model list and the exact id a request names the model by, a health
/// check that asks no routine question that would load the model, thinking turned off with reasoning effort "none", and the fleet
/// features that need Ollama's own API leaving it out.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class JunieNodeTests : IDisposable
{
    private const string Model = "Qwen4-35B-A3B-UD-Q3_K_XL";
    private const string Key = "test-key-1";
    private const string Address = "http://worker-a.example.test:19239/v1";
    private const string ModelList = "{\"object\":\"list\",\"data\":[{\"id\":\"Qwen4-35B-A3B-UD-Q3_K_XL\",\"object\":\"model\",\"owned_by\":\"local\"}]}";
    private const string Completion = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}";

    private readonly ScratchFolder _directory = new("fleet-junie-", ScratchTeardown.Tolerant);
    private readonly JunieEnvironment _environment = new();

    public void Dispose()
    {
        _environment.Dispose();
        _directory.Dispose();
    }

    // Junie Local's gateway as the fleet meets it: with a key required, a request without it (or with another) is answered with 401,
    // and a chat request names the model by its exact id or is answered with 404 (the gateway takes no other spelling).
    private sealed class Gateway : HttpMessageHandler
    {
        private readonly object _gate = new();

        public string? RequiredKey { get; init; }

        /// <summary>True to play a plain OpenAI-compatible server, which takes any model name, instead of Junie Local's gateway.</summary>
        public bool AnyModelName { get; init; }

        public Dictionary<string, string> Replies { get; } = new() { ["/v1/models"] = ModelList, ["/v1/chat/completions"] = Completion };

        /// <summary>Every request in arrival order: its path, the Authorization header it carried and its body.</summary>
        public List<(string Path, string? Authorization, string Body)> Seen { get; } = [];

        public IReadOnlyList<string> Paths
        {
            get
            {
                lock (_gate)
                {
                    return [.. Seen.Select(seen => seen.Path)];
                }
            }
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            string path = request.RequestUri!.AbsolutePath;
            string? authorization = request.Headers.Authorization?.ToString();
            lock (_gate)
            {
                Seen.Add((path, authorization, body));
            }

            if (RequiredKey is not null && authorization != $"Bearer {RequiredKey}")
            {
                return TestDoubles.JsonReply("{\"detail\":\"Invalid API key\"}", HttpStatusCode.Unauthorized);
            }

            return !AnyModelName && path.EndsWith("/chat/completions", StringComparison.Ordinal) && !NamesTheModelExactly(body)
                ? TestDoubles.JsonReply("{\"detail\":\"model_not_found\"}", HttpStatusCode.NotFound)
                : TestDoubles.JsonReply(Replies.GetValueOrDefault(path, "{}"));
        }

        private static bool NamesTheModelExactly(string body)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(body);
                return document.RootElement.TryGetProperty("model", out JsonElement named) && named.GetString() == Model;
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }

    private IConfiguration ConfigurationFile() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();

    private FleetConfigStore ConfigStore() => new(ConfigurationFile());

    private static FleetNodeConfig Hub => new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);

    private FleetHealthMonitor Monitor(string model, Gateway gateway)
    {
        FleetConfigStore store = ConfigStore();
        store.Save(store.Current with { Nodes = [Hub, new("fast", Address, model, "worker", "standard", Api: "junie")] });
        return new FleetHealthMonitor(FleetOptions.Load(ConfigurationFile(), store), TestHttpClientFactory.Shared(gateway));
    }

    // The machines of a saved config: the hub and one machine at this address with this engine.
    private IReadOnlyList<FleetNodeDefinition> SavedNodes(string address, string? api)
    {
        FleetConfigStore store = ConfigStore();
        store.Save(store.Current with { Nodes = [Hub, new("fast", address, Model, "worker", "standard", Api: api)] });
        return FleetOptions.Load(ConfigurationFile(), store).Nodes;
    }

    private static IChatClient Client(Gateway gateway, string model = Model, string api = "junie", string thinking = NodeThinking.Off,
        string address = Address) =>
        OllamaNodeClient.Create(new OllamaNodeConnection(new Uri(address), model, api, 32768, TimeSpan.FromSeconds(30), thinking, gateway), NullLogger.Instance);

    // Junie Local's own settings file, written to a scratch folder and made the one the fleet reads.
    private string WriteSettings(string json, string name = "server-config.json")
    {
        string path = _directory.WriteFile(name, json);
        _environment.UseSettingsFile(path);
        return path;
    }

    // ---- the address and the node's kind ----

    [Theory]
    [InlineData("http://worker-a.example.test:19239", "http://worker-a.example.test:19239/v1")]
    [InlineData("http://worker-a.example.test:19239/v1", "http://worker-a.example.test:19239/v1")]
    public void A_junie_address_is_saved_with_its_api_path(string written, string saved)
    {
        FleetConfigStore store = ConfigStore();

        FleetConfig config = store.Save(store.Current with { Nodes = [Hub, new("fast", written, Model, "worker", Api: " Junie ")] });

        FleetNodeConfig node = config.Nodes.Single(entry => entry.Name == "fast");
        Assert.Equal("junie", node.Api);
        Assert.Equal(saved, node.Url);
    }

    [Fact]
    public void Magnitudes_path_is_refused_for_a_junie_node_and_the_refusal_of_an_unknown_api_names_junie()
    {
        FleetConfigStore store = ConfigStore();

        InvalidOperationException wrongPath = Assert.Throws<InvalidOperationException>(() =>
            store.Save(store.Current with { Nodes = [Hub, new("fast", "http://w.example.test:19239/inference/v1", Model, "worker", Api: "junie")] }));
        Assert.Contains("/v1", wrongPath.Message);

        InvalidOperationException wrongApi = Assert.Throws<InvalidOperationException>(() =>
            store.Save(store.Current with { Nodes = [Hub, new("fast", "http://w.example.test/v1", "m", "worker", Api: "vllm")] }));
        Assert.Contains("junie", wrongApi.Message);
    }

    [Fact]
    public void The_node_keeps_its_path_and_is_left_out_of_what_needs_ollama()
    {
        FleetConfigStore store = ConfigStore();
        store.Save(store.Current with { Nodes = [Hub, new("fast", Address, Model, "worker", Api: "junie")] });

        FleetNodeDefinition node = FleetOptions.Load(ConfigurationFile(), store).GetNode("fast");

        Assert.Equal(Address, node.OpenAiEndpoint.ToString().TrimEnd('/'));
        Assert.Equal(Address + "/models", node.ModelsEndpoint.ToString());
        Assert.True(node.IsJunie);
        Assert.True(node.HoldsOneModel);
        Assert.True(node.SpeaksOpenAi);
        Assert.False(node.IsOllama);
        Assert.False(node.IsMagnitude);
    }

    [Fact]
    public void Junies_model_list_has_ids_only_so_the_id_is_the_name_and_a_spelling_in_other_case_matches()
    {
        EngineModels.Entry entry = Assert.Single(EngineModels.Parse(JsonSerializer.Deserialize<EngineModels.ModelsReply>(ModelList)));

        Assert.Equal(Model, entry.Id);
        Assert.Equal(Model, entry.Name);
        Assert.True(EngineModels.Matches(entry, "qwen4-35b-a3b-ud-q3_k_xl"));
        Assert.False(EngineModels.Matches(entry, "qwen4:35b"));
    }

    // ---- the health check ----

    [Theory]
    [InlineData(Model)]
    [InlineData("qwen4-35b-a3b-ud-q3_k_xl")]
    public async Task A_listed_model_is_ready_without_a_question_that_would_load_it(string model)
    {
        _environment.UseKey(Key);
        var gateway = new Gateway { RequiredKey = Key };

        NodeHealthSnapshot snapshot = await Monitor(model, gateway).GetNodeAsync("fast", forceProbe: true);

        Assert.True(snapshot.Ready);
        // The model list and the status are read; no question that would load the model is asked.
        Assert.Equal(["/v1/models", "/v1/status"], gateway.Paths);
    }

    [Fact]
    public async Task A_model_junie_does_not_list_is_missing()
    {
        var gateway = new Gateway();

        NodeHealthSnapshot snapshot = await Monitor("other:7b", gateway).GetNodeAsync("fast", forceProbe: true);

        Assert.False(snapshot.Ready);
        Assert.Equal("model_missing", snapshot.Failure);
    }

    // The gateway takes the model's exact id only, so the question names the model by the id the gateway lists, whatever case the node's setting is in.
    [Theory]
    [InlineData(Model)]
    [InlineData("qwen4-35b-a3b-ud-q3_k_xl")]
    public async Task A_forced_probe_asks_with_thinking_off_and_the_key(string configured)
    {
        _environment.UseKey(Key);
        var gateway = new Gateway { RequiredKey = Key };

        NodeHealthSnapshot snapshot = await Monitor(configured, gateway).GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Null(snapshot.Failure);
        (string Path, string? Authorization, string Body) question = Assert.Single(gateway.Seen, seen => seen.Path == "/v1/chat/completions");
        JsonElement body = JsonDocument.Parse(question.Body).RootElement;
        Assert.Equal("none", body.GetProperty("reasoning_effort").GetString());
        Assert.Equal(Model, body.GetProperty("model").GetString());
        Assert.Equal($"Bearer {Key}", question.Authorization);
    }

    [Fact]
    public async Task A_gateway_that_refuses_the_key_is_reported_as_unauthorized_and_not_as_a_missing_model()
    {
        _environment.UseKey("a-key-the-gateway-does-not-know");
        var gateway = new Gateway { RequiredKey = Key };

        NodeHealthSnapshot snapshot = await Monitor(Model, gateway).GetNodeAsync("fast", forceProbe: true);

        Assert.False(snapshot.Ready);
        Assert.Equal("unauthorized", snapshot.Failure);
    }

    [Fact]
    public async Task A_node_with_no_key_set_sends_no_authorization_header()
    {
        var gateway = new Gateway();

        await Monitor(Model, gateway).GetNodeAsync("fast", forceProbe: true);

        Assert.All(gateway.Seen, seen => Assert.Null(seen.Authorization));
    }

    // ---- where the key comes from ----

    // A request address: the host on Junie Local's usual port unless a test names another.
    private static Uri At(string host, int port = JunieSettings.DefaultPort) => new($"http://{host}:{port}/v1/models");

    [Fact]
    public void The_key_setting_goes_to_a_junie_server_at_any_address_and_to_no_other_kind_of_server()
    {
        _environment.UseKey("from-the-setting");

        Assert.Equal("from-the-setting", NodeApi.KeyFor("junie", At("worker-a.example.test")));
        Assert.Equal("from-the-setting", NodeApi.KeyFor("junie", At("worker-a.example.test", 9000)));
        Assert.Equal("from-the-setting", NodeApi.KeyFor(" Junie ", At("127.0.0.1")));
        Assert.Equal("from-the-setting", NodeApi.KeyFor("junie", null));
        Assert.Null(NodeApi.KeyFor("ollama", At("worker-a.example.test")));
        Assert.Null(NodeApi.KeyFor(null, At("127.0.0.1")));
        Assert.Null(NodeApi.KeyFor("openai", At("127.0.0.1")));
        Assert.Null(NodeApi.KeyFor("magnitude", At("127.0.0.1")));
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("127.0.0.2", true)]
    [InlineData("localhost", true)]
    [InlineData("LOCALHOST", true)]
    [InlineData("[::1]", true)]
    [InlineData("worker-a.example.test", false)]
    [InlineData("192.0.2.10", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("localhost.example.test", false)]
    public void Junie_locals_own_settings_give_the_key_for_an_address_on_this_computer_only(string host, bool read)
    {
        WriteSettings("{\"port\":19239,\"api_key\":\"from-the-file\"}");

        Assert.Equal(read ? "from-the-file" : null, NodeApi.KeyFor("junie", At(host)));
    }

    [Theory]
    [InlineData("{\"port\":19239,\"api_key\":\"from-the-file\"}", 19239, true)]
    [InlineData("{\"port\":19239,\"api_key\":\"from-the-file\"}", 11434, false)]
    [InlineData("{\"port\":19239,\"api_key\":\"from-the-file\"}", 80, false)]
    [InlineData("{\"port\":20500,\"api_key\":\"from-the-file\"}", 20500, true)]
    [InlineData("{\"port\":20500,\"api_key\":\"from-the-file\"}", 19239, false)]
    [InlineData("{\"api_key\":\"from-the-file\"}", 19239, true)]
    [InlineData("{\"api_key\":\"from-the-file\"}", 20500, false)]
    public void Junie_locals_own_settings_give_the_key_for_the_port_its_gateway_listens_on_only(string content, int port, bool read)
    {
        WriteSettings(content);

        Assert.Equal(read ? "from-the-file" : null, NodeApi.KeyFor("junie", At("127.0.0.1", port)));
    }

    [Theory]
    [InlineData("{\"port\":0,\"api_key\":\"from-the-file\"}")]
    [InlineData("{\"port\":-1,\"api_key\":\"from-the-file\"}")]
    [InlineData("{\"port\":70000,\"api_key\":\"from-the-file\"}")]
    [InlineData("{\"port\":19239.5,\"api_key\":\"from-the-file\"}")]
    [InlineData("{\"port\":\"19239\",\"api_key\":\"from-the-file\"}")]
    [InlineData("{\"port\":null,\"api_key\":\"from-the-file\"}")]
    public void A_settings_file_that_does_not_say_where_the_gateway_listens_gives_no_key(string content)
    {
        WriteSettings(content);

        Assert.Null(NodeApi.KeyFor("junie", At("127.0.0.1")));
    }

    [Fact]
    public void A_request_with_no_address_gets_no_key_from_the_settings_file()
    {
        WriteSettings("{\"api_key\":\"from-the-file\"}");

        Assert.Null(NodeApi.KeyFor("junie", null));
    }

    [Theory]
    [InlineData("http://127.0.0.1:19239/v1/models", true)]
    [InlineData("http://localhost:19239/v1/chat/completions", true)]
    [InlineData("http://127.0.0.1:11434/v1/models", false)]
    [InlineData("http://worker-a.example.test:19239/v1/models", false)]
    public void A_request_carries_the_key_from_junie_locals_settings_only_to_its_gateway_on_this_computer(string url, bool carried)
    {
        WriteSettings("{\"port\":19239,\"api_key\":\"from-the-file\"}");

        using HttpRequestMessage request = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Get, url), "junie");

        Assert.Equal(carried ? "Bearer from-the-file" : null, request.Headers.Authorization?.ToString());
    }

    [Fact]
    public void The_key_setting_wins_over_the_settings_file()
    {
        WriteSettings("{\"api_key\":\"from-the-file\"}");
        _environment.UseKey("from-the-setting");

        Assert.Equal("from-the-setting", NodeApi.KeyFor("junie", At("127.0.0.1")));
    }

    [Fact]
    public void A_settings_file_that_changes_is_read_again()
    {
        string path = WriteSettings("{\"api_key\":\"first\"}");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("first", NodeApi.KeyFor("junie", At("127.0.0.1")));

        File.WriteAllText(path, "{\"port\":20500,\"api_key\":\"second\"}");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 1, 0, DateTimeKind.Utc));

        Assert.Null(NodeApi.KeyFor("junie", At("127.0.0.1")));
        Assert.Equal("second", NodeApi.KeyFor("junie", At("127.0.0.1", 20500)));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[]")]
    [InlineData("{\"port\":19239}")]
    [InlineData("{\"api_key\":\"\"}")]
    [InlineData("{\"api_key\":\"   \"}")]
    [InlineData("{\"api_key\":5}")]
    public void A_settings_file_without_a_usable_key_gives_none(string content)
    {
        WriteSettings(content);

        Assert.Null(NodeApi.KeyFor("junie", At("127.0.0.1")));
    }

    [Fact]
    public void A_missing_settings_file_gives_no_key()
    {
        _environment.UseSettingsFile(Path.Combine(_directory, "not-there.json"));

        Assert.Null(NodeApi.KeyFor("junie", At("127.0.0.1")));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    public void A_settings_file_saved_with_a_byte_order_mark_still_gives_its_key(string encoding)
    {
        System.Text.Encoding written = System.Text.Encoding.GetEncoding(encoding);
        string path = Path.Combine(_directory, "bom-config.json");
        File.WriteAllBytes(path, [.. written.GetPreamble(), .. written.GetBytes("{\"port\":19239,\"api_key\":\"from-the-file\"}")]);
        _environment.UseSettingsFile(path);

        Assert.Equal("from-the-file", NodeApi.KeyFor("junie", At("127.0.0.1")));
    }

    [Fact]
    public void A_settings_file_that_is_busy_for_a_moment_keeps_the_key_read_from_it_before()
    {
        string path = WriteSettings("{\"port\":19239,\"api_key\":\"first\"}");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("first", NodeApi.KeyFor("junie", At("127.0.0.1")));

        // The file has changed and its writer still has it open, so it cannot be read just now.
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 1, 0, DateTimeKind.Utc));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("first", NodeApi.KeyFor("junie", At("127.0.0.1")));
        }

        // Free again: the change is read.
        File.WriteAllText(path, "{\"port\":19239,\"api_key\":\"second\"}");
        File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 2, 0, DateTimeKind.Utc));
        Assert.Equal("second", NodeApi.KeyFor("junie", At("127.0.0.1")));
    }

    [Fact]
    public void A_settings_file_that_cannot_be_read_and_was_never_read_gives_no_key()
    {
        string path = WriteSettings("{\"port\":19239,\"api_key\":\"first\"}");
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Null(NodeApi.KeyFor("junie", At("127.0.0.1")));
        }

        Assert.Equal("first", NodeApi.KeyFor("junie", At("127.0.0.1")));
    }

    [Fact]
    public void A_command_a_model_runs_is_not_given_the_engine_key_settings()
    {
        _environment.UseKey(Key);
        _environment.UseMagnitudeKey("magnitudes-key");

        System.Diagnostics.ProcessStartInfo start = HubShellTools.CreateStartInfo(new HubShellCommand("dotnet", null, ["--version"], null));

        Assert.False(start.Environment.ContainsKey(NodeApi.JunieKeyVariable));
        Assert.False(start.Environment.ContainsKey(NodeApi.MagnitudeKeyVariable));
        Assert.Contains(start.Environment, pair => pair.Key.Equals("PATH", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Magnitude_keeps_its_own_setting_and_never_reads_junies_file()
    {
        WriteSettings("{\"api_key\":\"junies-key\"}");
        _environment.UseMagnitudeKey("magnitudes-key");

        Assert.Equal("magnitudes-key", NodeApi.KeyFor("magnitude", At("127.0.0.1")));
        _environment.UseMagnitudeKey(null);
        Assert.Null(NodeApi.KeyFor("magnitude", At("127.0.0.1")));
    }

    [Fact]
    public void A_request_for_a_junie_node_carries_the_key_and_one_for_another_kind_does_not()
    {
        _environment.UseKey(Key);
        using var forJunie = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Get, "http://worker-a.example.test:19239/v1/models"), "junie");
        using var forOllama = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Get, "http://worker-a.example.test:11434/api/tags"), null);

        Assert.Equal($"Bearer {Key}", forJunie.Headers.Authorization?.ToString());
        Assert.Null(forOllama.Headers.Authorization);
    }

    // ---- the chat client ----

    [Fact]
    public async Task The_chat_client_names_the_exact_model_id_and_carries_the_key_on_every_request()
    {
        _environment.UseKey(Key);
        var gateway = new Gateway { RequiredKey = Key };
        IChatClient client = Client(gateway, model: "qwen4-35b-a3b-ud-q3_k_xl");

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "write the file")]);

        Assert.Equal("OK", response.Text);
        (string Path, string? Authorization, string Body) chat = Assert.Single(gateway.Seen, seen => seen.Path == "/v1/chat/completions");
        Assert.Equal(Model, JsonDocument.Parse(chat.Body).RootElement.GetProperty("model").GetString());
        Assert.All(gateway.Seen, seen => Assert.Equal($"Bearer {Key}", seen.Authorization));
    }

    [Fact]
    public async Task A_key_that_changes_while_the_backend_runs_is_used_by_the_next_request()
    {
        var gateway = new Gateway();
        IChatClient client = Client(gateway);

        _environment.UseKey("first-key");
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "one")]);
        _environment.UseKey("second-key");
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "two")]);

        Assert.Equal(
            ["Bearer first-key", "Bearer second-key"],
            gateway.Seen.Where(seen => seen.Path == "/v1/chat/completions").Select(seen => seen.Authorization));
    }

    [Fact]
    public async Task A_server_of_another_kind_is_never_given_junies_key()
    {
        _environment.UseKey(Key);
        var gateway = new Gateway { AnyModelName = true };
        IChatClient client = Client(gateway, model: "m", api: "openai", address: "http://worker-a.example.test:11434/v1");

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "write the file")]);

        Assert.DoesNotContain(gateway.Seen, seen => seen.Authorization?.Contains(Key, StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData(NodeThinking.Off, "none")]
    [InlineData(NodeThinking.Model, null)]
    public async Task The_chat_client_turns_thinking_off_when_the_node_says_off(string thinking, string? expected)
    {
        var gateway = new Gateway();
        IChatClient client = Client(gateway, thinking: thinking);

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "write the file")]);

        JsonElement body = JsonDocument.Parse(Assert.Single(gateway.Seen, seen => seen.Path == "/v1/chat/completions").Body).RootElement;
        string? sent = body.TryGetProperty("reasoning_effort", out JsonElement effort) ? effort.GetString() : null;
        Assert.Equal(expected, sent);
    }

    [Fact]
    public void Triage_on_a_junie_fallback_goes_to_the_ollama_beside_it()
    {
        FleetConfigStore store = ConfigStore();
        var junieHub = new FleetNodeDefinition("hub", new Uri("http://127.0.0.1:19239/v1"), Model, "hub", FleetTiers.Heavy, false, true, Api: "junie");

        OllamaNodeConnection connection = FleetRouterBuilder.TriageConnection(store.Current, junieHub, TimeSpan.FromSeconds(30));

        Assert.Equal("http://127.0.0.1:11434/v1", connection.OpenAiEndpoint.ToString().TrimEnd('/'));
        Assert.Null(connection.Api);
        Assert.Equal(store.Current.TriageModel, connection.Model);
    }

    // ---- the Config panel's model list ----

    [Fact]
    public async Task The_config_panel_lists_junies_model_when_it_is_told_the_engine_and_never_returns_the_key()
    {
        _environment.UseKey(Key);
        var gateway = new Gateway { RequiredKey = Key };

        IResult result = await ConfigEndpoints.InstalledModelsResultAsync(new Uri(Address), TestHttpClientFactory.Shared(gateway), CancellationToken.None,
            "junie", SavedNodes(Address, "junie"));

        string json = JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Contains(Model, json, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, json, StringComparison.Ordinal);
        Assert.Equal(["/v1/models"], gateway.Paths);
    }

    [Fact]
    public async Task The_same_address_is_read_as_ollama_when_no_engine_is_given()
    {
        var gateway = new Gateway();
        gateway.Replies["/api/tags"] = "{\"models\":[]}";

        await ConfigEndpoints.InstalledModelsResultAsync(new Uri(Address), TestHttpClientFactory.Shared(gateway), CancellationToken.None);

        Assert.Equal(["/api/tags"], gateway.Paths);
    }

    [Fact]
    public async Task The_config_panel_says_how_to_give_the_key_when_junie_asks_for_one()
    {
        var gateway = new Gateway { RequiredKey = Key };

        IResult result = await ConfigEndpoints.InstalledModelsResultAsync(new Uri(Address), TestHttpClientFactory.Shared(gateway), CancellationToken.None,
            "junie", SavedNodes(Address, "junie"));

        Assert.Equal(StatusCodes.Status502BadGateway, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        string json = JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Contains("FLEET_JUNIE_API_KEY", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, json, StringComparison.Ordinal);
    }

    // The route takes any address a caller types, so the key an environment setting holds goes only where the fleet already uses it.

    [Fact]
    public async Task The_config_panel_does_not_send_the_key_setting_to_an_address_no_saved_machine_uses()
    {
        _environment.UseKey(Key);
        var gateway = new Gateway { RequiredKey = Key };

        IResult result = await ConfigEndpoints.InstalledModelsResultAsync(new Uri(Address), TestHttpClientFactory.Shared(gateway), CancellationToken.None, "junie");

        Assert.Equal([null], gateway.Seen.Select(seen => seen.Authorization));
        Assert.Equal(StatusCodes.Status502BadGateway, Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        string json = JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.Contains("save the machine", json, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://worker-a.example.test:19240", "junie")]
    [InlineData("http://worker-b.example.test:19239", "junie")]
    [InlineData("http://worker-a.example.test:19239", null)]
    [InlineData("http://worker-a.example.test:19239", "magnitude")]
    public async Task A_saved_machine_of_another_port_host_or_kind_does_not_unlock_the_key_setting(string savedAddress, string? savedApi)
    {
        _environment.UseKey(Key);
        var gateway = new Gateway { RequiredKey = Key };

        await ConfigEndpoints.InstalledModelsResultAsync(new Uri(Address), TestHttpClientFactory.Shared(gateway), CancellationToken.None,
            "junie", SavedNodes(savedAddress, savedApi));

        Assert.Equal([null], gateway.Seen.Select(seen => seen.Authorization));
    }

    [Theory]
    [InlineData("http://127.0.0.1:19239/v1")]
    [InlineData("http://localhost:19239/v1")]
    [InlineData("http://[::1]:19239/v1")]
    [InlineData("http://127.0.0.1:20500/v1")]
    public async Task The_config_panel_sends_the_key_setting_to_this_computer(string address)
    {
        _environment.UseKey(Key);
        var gateway = new Gateway { RequiredKey = Key };

        IResult result = await ConfigEndpoints.InstalledModelsResultAsync(new Uri(address), TestHttpClientFactory.Shared(gateway), CancellationToken.None, "junie");

        Assert.Equal([$"Bearer {Key}"], gateway.Seen.Select(seen => seen.Authorization));
        Assert.Contains(Model, JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_config_panel_does_not_send_magnitudes_key_setting_to_an_address_no_saved_machine_uses()
    {
        _environment.UseMagnitudeKey("magnitudes-key");
        var server = new Gateway { RequiredKey = "magnitudes-key" };
        server.Replies["/inference/v1/models"] = ModelList;
        const string magnitudeAddress = "http://worker-a.example.test:10100/inference/v1";

        IResult unsaved = await ConfigEndpoints.InstalledModelsResultAsync(new Uri(magnitudeAddress), TestHttpClientFactory.Shared(server), CancellationToken.None);
        IResult saved = await ConfigEndpoints.InstalledModelsResultAsync(new Uri(magnitudeAddress), TestHttpClientFactory.Shared(server), CancellationToken.None,
            null, SavedNodes(magnitudeAddress, "magnitude"));

        Assert.Equal([null, "Bearer magnitudes-key"], server.Seen.Select(seen => seen.Authorization));
        Assert.Equal(StatusCodes.Status502BadGateway, Assert.IsAssignableFrom<IStatusCodeHttpResult>(unsaved).StatusCode);
        Assert.Contains(Model, JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(saved).Value), StringComparison.Ordinal);
    }
}
