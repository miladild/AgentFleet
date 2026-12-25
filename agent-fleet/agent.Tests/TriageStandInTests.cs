using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>Who picks the machine for a chat while the routing model gives no answer.</summary>
public sealed class TriageStandInTests : ContextTestBase
{
    private const string LightHost = "192.0.2.50";

    private readonly ManualClock _clock = new();
    private readonly Picker _routingModel = new("light");
    private readonly Picker _light = new("light");
    private readonly RecordingNodeClient _hubAnswers = new();
    private readonly RecordingNodeClient _standardAnswers = new();
    private readonly RecordingNodeClient _lightAnswers = new();
    private bool _lightIsUp = true;

    // Answers every question with one machine's name, or fails.
    private sealed class Picker(string node) : ChatClientStub
    {
        public string Node { get; set; } = node;
        public bool Fails { get; set; }
        public int Asked { get; private set; }

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Asked++;
            return Fails
                ? throw new HttpRequestException("connection refused")
                : Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"{{\"node\":\"{Node}\"}}")));
        }
    }

    private FleetRoutingChatClient Router(bool withStandIn = true)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FLEET_CONFIG_PATH"] = Path.Combine(Root, "fleet.config.json"),
            ["FLEET_PLANS_DIR"] = Path.Combine(Root, "plans"),
            ["HUB_OLLAMA_MODEL"] = "test-model"
        }).Build();
        var store = new FleetConfigStore(configuration);
        store.Save(store.Current with
        {
            Nodes =
            [
                store.Current.Nodes[0],
                new FleetNodeConfig("standard", "http://192.0.2.4:11434/v1", "test-model", "everyday", FleetTiers.Standard),
                new FleetNodeConfig("light", $"http://{LightHost}:11434/v1", "test-model", "quick", FleetTiers.Light)
            ]
        });
        FleetOptions options = FleetOptions.Load(configuration, store);
        var health = new FleetHealthMonitor(options, new TestHttpClientFactory(() => new HealthyNodeHandler("test-model:latest",
            request => request.RequestUri!.Host == LightHost && !_lightIsUp ? HttpStatusCode.ServiceUnavailable : null), infiniteTimeout: false));
        FleetNodeDefinition Node(string name) => options.Nodes.Single(node => node.Name == name);
        return new FleetRoutingChatClient(
            _routingModel,
            [new(options.Nodes.Single(node => node.Fallback), _hubAnswers), new(Node("standard"), _standardAnswers), new(Node("light"), _lightAnswers)],
            new FleetRouterServices(health, new FleetModeService(store), new FleetPlanModeService(store), new FleetPlanStore(configuration),
                new HashSet<string>(), new FleetActivityLog(), NullLogger.Instance),
            standIn: withStandIn ? new TriageStandIn([new FleetRouteTarget(Node("light"), _light)], health, _clock) : null);
    }

    private static async Task AskAsync(FleetRoutingChatClient router)
    {
        await foreach (ChatResponseUpdate _ in router.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "what does % do?")])) { }
    }

    private (int Hub, int Standard, int Light) Answered => (_hubAnswers.Calls.Count, _standardAnswers.Calls.Count, _lightAnswers.Calls.Count);

    [Fact]
    public async Task While_the_routing_model_answers_the_light_machine_is_not_asked_to_pick()
    {
        _routingModel.Node = "standard";

        await AskAsync(Router());

        Assert.Equal((0, 1, 0), Answered);
        Assert.Equal(0, _light.Asked);
    }

    [Theory]
    [InlineData("light", 0, 0, 1)]
    [InlineData("standard", 0, 1, 0)]
    public async Task When_the_routing_model_fails_the_light_machine_picks(string picks, int hub, int standard, int light)
    {
        _routingModel.Fails = true;
        _light.Node = picks;

        await AskAsync(Router());

        Assert.Equal((hub, standard, light), Answered);
    }

    [Fact]
    public async Task A_failed_routing_model_is_left_alone_for_a_minute_and_then_asked_again()
    {
        _routingModel.Fails = true;
        FleetRoutingChatClient router = Router();
        await AskAsync(router);
        _clock.Advance(TimeSpan.FromSeconds(59));
        await AskAsync(router);
        Assert.Equal(1, _routingModel.Asked);

        _routingModel.Fails = false;
        _clock.Advance(TimeSpan.FromSeconds(2));
        await AskAsync(router);

        Assert.Equal(2, _routingModel.Asked);
        Assert.Equal(2, _light.Asked);
    }

    [Theory]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public async Task Without_an_answer_from_either_the_fallback_machine_takes_the_chat(bool withStandIn, bool lightIsUp, bool lightAnswers)
    {
        _routingModel.Fails = true;
        _lightIsUp = lightIsUp;
        _light.Fails = !lightAnswers;

        await AskAsync(Router(withStandIn));

        Assert.Equal((1, 0, 0), Answered);
    }

    [Theory]
    [InlineData("http://192.0.2.50:11434/v1", FleetTiers.Light, null, true)]
    [InlineData("http://192.0.2.50:11434/v1", FleetTiers.Standard, null, false)]
    [InlineData("http://192.0.2.50:18080/v1", FleetTiers.Light, NodeApi.Strata, false)]
    [InlineData("http://127.0.0.1:11434/v1", FleetTiers.Light, null, false)]
    public void Only_a_light_Ollama_on_another_computer_may_pick(string address, string tier, string? api, bool expected) =>
        Assert.Equal(expected, TriageStandIn.CanBe(new FleetNodeDefinition("m", new Uri(address), "model", "", tier, Vision: false, Fallback: false, Api: api)));

    [Fact]
    public void A_machine_whose_model_thinks_first_may_not_pick() =>
        Assert.False(TriageStandIn.CanBe(new FleetNodeDefinition("m", new Uri("http://192.0.2.50:11434/v1"), "model", "", FleetTiers.Light, Vision: false,
            Fallback: false, Thinking: NodeThinking.Model)));
}
