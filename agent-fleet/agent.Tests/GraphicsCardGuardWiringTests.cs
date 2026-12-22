using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// Where the graphics-card guard stands between an Ollama model and a one-model engine: before a chat request reaches Junie Local or
/// Magnitude, and before the plan-start warm-up asks the question that makes the engine load its model. A request or a question is
/// not sent while a model on the Ollama beside the engine holds the card and will not leave it; a model that can be unloaded is
/// unloaded first. Any other kind of machine never meets the guard. Nothing here reaches a real server.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class GraphicsCardGuardWiringTests : IDisposable
{
    private static readonly ChatMessage[] Hello = [new(ChatRole.User, "hello")];

    private readonly ScratchFolder _directory = new("fleet-card-guard-", ScratchTeardown.Tolerant);
    private readonly JunieEnvironment _environment = new();
    private readonly ManualClock _clock = new();

    public void Dispose()
    {
        _environment.Dispose();
        _directory.Dispose();
    }

    private static IChatClient Client(FakeJunieGateway gateway, GraphicsCardGuard? guard, string api) =>
        OllamaNodeClient.Create(
            new OllamaNodeConnection(new Uri(FakeJunieGateway.Address), FakeJunieGateway.Model, api, 32768, TimeSpan.FromSeconds(30),
                Handler: gateway, CardGuard: guard),
            NullLogger.Instance);

    // ---- a chat request to the engine ----

    [Theory]
    [InlineData("junie")]
    [InlineData("magnitude")]
    public async Task A_chat_request_to_a_one_model_engine_is_turned_away_while_an_ollama_model_holds_the_card(string api)
    {
        var gateway = new FakeJunieGateway();
        var card = new FakeCardOllama { WillUnload = false };
        card.Loaded.Add(("stuck-model:latest", 6 * FakeCardOllama.Gigabyte));

        ClientResultException refused = await Assert.ThrowsAsync<ClientResultException>(
            () => Client(gateway, card.Guard(), api).GetResponseAsync(Hello));

        Assert.Equal(409, refused.Status);
        Assert.Contains("stuck-model:latest", refused.Message, StringComparison.Ordinal);
        Assert.Empty(gateway.Questions);

        // A plan step that meets the refusal waits for the machine and asks again; it is not counted as the model's own failure.
        Assert.True(MachineAssignment.IsTransient(refused));
    }

    [Theory]
    [InlineData("junie")]
    [InlineData("magnitude")]
    public async Task A_chat_request_to_a_one_model_engine_goes_ahead_once_the_ollama_models_are_off_the_card(string api)
    {
        int heldWhenAsked = -1;
        var card = new FakeCardOllama();
        card.Loaded.Add(("small-router:latest", 3 * FakeCardOllama.Gigabyte));
        var gateway = new FakeJunieGateway
        {
            OnChat = (_, _, _) =>
            {
                heldWhenAsked = card.Loaded.Count;
                return Task.FromResult(TestDoubles.JsonReply(FakeJunieGateway.Completion));
            }
        };

        ChatResponse answer = await Client(gateway, card.Guard(), api).GetResponseAsync(Hello);

        Assert.Equal("OK", answer.Text);
        Assert.Equal(["small-router:latest keep_alive 0"], card.Unloads);
        Assert.Equal(0, heldWhenAsked);
    }

    [Fact]
    public async Task A_machine_that_is_not_a_one_model_engine_never_meets_the_guard()
    {
        var gateway = new FakeJunieGateway();
        var card = new FakeCardOllama { WillUnload = false };
        card.Loaded.Add(("stuck-model:latest", 6 * FakeCardOllama.Gigabyte));

        ChatResponse answer = await Client(gateway, card.Guard(), api: "openai").GetResponseAsync(Hello);

        Assert.Equal("OK", answer.Text);
        Assert.Equal(0, card.Reads);
    }

    [Fact]
    public async Task Without_a_guard_the_chat_request_goes_as_it_always_did()
    {
        var gateway = new FakeJunieGateway();

        ChatResponse answer = await Client(gateway, guard: null, api: "junie").GetResponseAsync(Hello);

        Assert.Equal("OK", answer.Text);
    }

    // ---- the warm-up question ----

    private IConfiguration ConfigurationFile() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();

    private static FleetNodeConfig Hub => new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);

    private FleetHealthMonitor Monitor(FakeJunieGateway gateway, GraphicsCardGuard? guard, params FleetNodeConfig[] nodes) =>
        Monitor(TestHttpClientFactory.Shared(gateway), guard, nodes);

    private FleetHealthMonitor Monitor(IHttpClientFactory machines, GraphicsCardGuard? guard, params FleetNodeConfig[] nodes)
    {
        FleetConfigStore store = new(ConfigurationFile());
        store.Save(store.Current with { Nodes = [Hub, .. nodes] });
        return new FleetHealthMonitor(FleetOptions.Load(ConfigurationFile(), store), machines, time: _clock, cardGuard: guard);
    }

    private static FleetNodeConfig Junie => new("fast", FakeJunieGateway.Address, FakeJunieGateway.Model, "worker", "standard", Api: "junie");

    [Fact]
    public async Task Warming_a_junie_machine_unloads_the_ollama_models_from_the_card_before_the_question_that_loads_it()
    {
        int heldWhenAsked = -1;
        var card = new FakeCardOllama();
        card.Loaded.Add(("small-router:latest", 3 * FakeCardOllama.Gigabyte));
        var gateway = new FakeJunieGateway
        {
            Status = FakeJunieGateway.Unloaded,
            OnChat = (_, _, _) =>
            {
                heldWhenAsked = card.Loaded.Count;
                return Task.FromResult(TestDoubles.JsonReply(FakeJunieGateway.Completion));
            }
        };
        FleetHealthMonitor monitor = Monitor(gateway, card.Guard(), Junie);

        await monitor.WarmAsync("fast");

        Assert.Single(gateway.Questions);
        Assert.Equal(0, heldWhenAsked);
        Assert.Equal(["small-router:latest keep_alive 0"], card.Unloads);
        Assert.True((await monitor.GetNodeAsync("fast")).Ready);
    }

    [Fact]
    public async Task Warming_a_junie_machine_asks_nothing_while_an_ollama_model_will_not_leave_the_card_and_records_why()
    {
        var card = new FakeCardOllama { WillUnload = false };
        card.Loaded.Add(("stuck-model:latest", 6 * FakeCardOllama.Gigabyte));
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded };
        FleetHealthMonitor monitor = Monitor(gateway, card.Guard(), Junie);

        await monitor.WarmAsync("fast");

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast");
        Assert.Empty(gateway.Questions);
        Assert.False(snapshot.Ready);
        Assert.Equal("inference_http_409", snapshot.Failure);
    }

    [Fact]
    public async Task A_forced_check_of_a_magnitude_machine_meets_the_guard_too()
    {
        var card = new FakeCardOllama { WillUnload = false };
        card.Loaded.Add(("stuck-model:latest", 6 * FakeCardOllama.Gigabyte));
        var gateway = new FakeJunieGateway();
        var magnitude = new FleetNodeConfig("mag", "http://worker-b.example.test:10100/inference/v1", FakeJunieGateway.Model, "worker", "standard", Api: "magnitude");
        FleetHealthMonitor monitor = Monitor(gateway, card.Guard(), magnitude);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("mag", forceProbe: true, forceInferenceProbe: true);

        Assert.Empty(gateway.Questions);
        Assert.Equal("inference_http_409", snapshot.Failure);
    }

    [Fact]
    public async Task A_forced_check_of_another_kind_of_machine_never_meets_the_guard()
    {
        var card = new FakeCardOllama { WillUnload = false };
        card.Loaded.Add(("stuck-model:latest", 6 * FakeCardOllama.Gigabyte));
        var plain = new FleetNodeConfig("plain", "http://worker-c.example.test:11434/v1", "m:latest", "worker", "standard");
        FleetHealthMonitor monitor = Monitor(TestHttpClientFactory.Healthy("m:latest"), card.Guard(), plain);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("plain", forceProbe: true, forceInferenceProbe: true);

        Assert.True(snapshot.Ready, snapshot.Failure);
        Assert.Equal(0, card.Reads);
    }

    [Fact]
    public async Task Without_a_guard_warming_asks_the_question_as_it_always_did()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded };
        FleetHealthMonitor monitor = Monitor(gateway, guard: null, Junie);

        await monitor.WarmAsync("fast");

        Assert.Single(gateway.Questions);
    }
}
