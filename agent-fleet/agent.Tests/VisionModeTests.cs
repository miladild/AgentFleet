using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>
/// A vision machine's mode: how it is saved and loaded, what a health check asks of it, what a routed image does, and what
/// the overall status reports. "off" contacts nothing; "ondemand" asks only for the model list; "always" is the usual check.
/// This file holds the setup and the saving and loading of the setting; VisionModeTests.Health.cs covers the health check,
/// VisionModeTests.Status.cs the overall status and the setup report, and VisionModeTests.Routing.cs the routed images.
/// </summary>
public sealed partial class VisionModeTests : IDisposable
{
    private readonly string _directory = ScratchPaths.Unique("fleet-vision-");

    public VisionModeTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private IConfiguration Configuration() => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json"),
            ["FLEET_PLANS_DIR"] = Path.Combine(_directory, "plans"),
            ["HUB_OLLAMA_MODEL"] = "m"
        })
        .Build();

    private FleetConfigStore ConfigStore() => new(Configuration());

    private FleetConfig Config(params FleetNodeConfig[] nodes) => ConfigStore().Current with { Nodes = nodes };

    private static FleetNodeConfig Hub() => new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);

    private static FleetNodeConfig Worker() => new("worker", "http://192.0.2.20:11434/v1", "m", "worker", "standard");

    private static FleetNodeConfig Vision(string? mode = null) =>
        new("vision", "http://192.0.2.10:11434/v1", "vision-m", "vision", Vision: true, VisionMode: mode);

    private static FleetConfig WithNodes(FleetConfigStore store, params FleetNodeConfig[] nodes) => store.Current with { Nodes = nodes };

    private FleetOptions Options(FleetConfigStore store) => FleetOptions.Load(Configuration(), store);

    // A machine that answers every request the health check or a routed image can make, and records each one.
    private sealed class Machine(string psJson) : HttpMessageHandler
    {
        public readonly List<string> Paths = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                await request.Content.ReadAsStringAsync(cancellationToken);
            }

            string path = request.RequestUri!.AbsolutePath;
            lock (Paths)
            {
                Paths.Add(path);
            }

            string json = path switch
            {
                "/api/tags" => "{\"models\":[{\"name\":\"vision-m:latest\"},{\"name\":\"m:latest\"}]}",
                "/api/ps" => psJson,
                "/api/chat" => "{\"model\":\"m\",\"message\":{\"role\":\"assistant\",\"content\":\"OK\"},\"done\":true,\"done_reason\":\"stop\"}",
                _ => "{}"
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private (FleetHealthMonitor Monitor, FleetOptions Options, Machine Machine) Health(FleetConfig config, string psJson = "{\"models\":[]}")
    {
        FleetConfigStore store = ConfigStore();
        store.Save(config);
        FleetOptions options = FleetOptions.Load(Configuration(), store);
        var machine = new Machine(psJson);
        return (new FleetHealthMonitor(options, new Factory(machine)), options, machine);
    }

    // ---- Saving and loading the setting ----

    [Theory]
    [InlineData("OFF", "off")]
    [InlineData(" Ondemand ", "ondemand")]
    [InlineData("on-demand", "ondemand")]
    [InlineData("On_Demand", "ondemand")]
    [InlineData("on demand", "ondemand")]
    [InlineData("Always", "always")]
    public void Spellings_are_saved_in_their_canonical_form(string written, string canonical)
    {
        FleetConfigStore store = ConfigStore();

        FleetConfig saved = store.Save(WithNodes(store, Hub(), Vision(written)));

        Assert.Equal(canonical, saved.Nodes[1].VisionMode);
    }

    [Fact]
    public void A_vision_machine_without_a_mode_is_saved_and_loaded_as_ondemand()
    {
        FleetConfigStore store = ConfigStore();

        FleetConfig saved = store.Save(WithNodes(store, Hub(), Vision()));

        Assert.Equal(NodeVisionMode.OnDemand, saved.Nodes[1].VisionMode);
        FleetNodeDefinition vision = Options(store).GetNode("vision");
        Assert.Equal(NodeVisionMode.OnDemand, vision.VisionMode);
        Assert.False(vision.IsTurnedOff);
    }

    [Fact]
    public void An_unknown_mode_is_refused_and_the_message_lists_the_three_choices()
    {
        FleetConfigStore store = ConfigStore();

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() =>
            store.Save(WithNodes(store, Hub(), Vision("sometimes"))));

        Assert.Contains("vision", refused.Message);
        Assert.Contains("sometimes", refused.Message);
        Assert.Contains("choose off, ondemand (the default) or always", refused.Message);
    }

    [Fact]
    public void A_text_machine_cannot_have_a_vision_mode()
    {
        FleetConfigStore store = ConfigStore();
        FleetNodeConfig text = Worker() with { VisionMode = "off" };

        InvalidOperationException refused = Assert.Throws<InvalidOperationException>(() => store.Save(WithNodes(store, Hub(), text)));

        Assert.Contains("worker", refused.Message);
        Assert.Contains("not a vision node", refused.Message);
    }

    [Fact]
    public void A_text_machine_has_no_mode_after_it_was_a_vision_machine()
    {
        FleetConfigStore store = ConfigStore();
        store.Save(WithNodes(store, Hub(), Vision("off")));

        // A save that changes the machine to a text machine and leaves the mode out must not carry "off" across.
        FleetConfig saved = store.Save(WithNodes(store, Hub(), Worker() with { VisionMode = NodeVisionMode.Resolve(false, null, "off") }));

        Assert.Null(saved.Nodes[1].VisionMode);
    }

    [Fact]
    public void The_mode_survives_a_save_and_a_load()
    {
        FleetConfigStore store = ConfigStore();
        store.Save(WithNodes(store, Hub(), Vision("off")));

        FleetConfigStore reloaded = ConfigStore();

        Assert.Equal("off", reloaded.Current.Nodes[1].VisionMode);
        Assert.True(Options(reloaded).GetNode("vision").IsTurnedOff);
    }

    [Fact]
    public void A_save_that_leaves_the_mode_out_keeps_the_previous_one_for_a_vision_machine()
    {
        Assert.Equal("off", NodeVisionMode.Resolve(vision: true, requested: null, previous: "off"));
        Assert.Equal("always", NodeVisionMode.Resolve(vision: true, requested: "always", previous: "off"));
        Assert.Null(NodeVisionMode.Resolve(vision: false, requested: null, previous: "off"));
    }

    [Fact]
    public void The_routing_fingerprint_changes_with_the_mode()
    {
        FleetConfigStore store = ConfigStore();
        // Saved configs, as the running app fingerprints them: the saved spelling is the canonical one.
        FleetConfig ondemand = store.Save(WithNodes(store, Hub(), Vision("ondemand")));
        FleetConfig off = store.Save(WithNodes(store, Hub(), Vision("off")));
        FleetConfig spelledOut = store.Save(WithNodes(store, Hub(), Vision("on demand")));

        Assert.NotEqual(FleetRoutingChatClient.Fingerprint(ondemand), FleetRoutingChatClient.Fingerprint(off));
        Assert.Equal(FleetRoutingChatClient.Fingerprint(ondemand), FleetRoutingChatClient.Fingerprint(spelledOut));
    }

    [Fact]
    public void An_address_used_only_by_a_turned_off_vision_machine_is_refused()
    {
        FleetConfigStore store = ConfigStore();
        store.Save(WithNodes(store, Hub(), Worker(), Vision("off")));
        IReadOnlyList<FleetNodeDefinition> nodes = Options(store).Nodes;

        Assert.True(NodeVisionMode.IsTurnedOffAt(nodes, new Uri("http://192.0.2.10:11434/api/tags")));
    }

    [Fact]
    public void An_address_with_a_text_machine_on_it_is_not_refused_while_the_vision_machine_is_off()
    {
        // The vision machine and a text worker can share one Ollama: the text worker must stay pullable and listable.
        FleetConfigStore store = ConfigStore();
        store.Save(WithNodes(store, Hub(), new FleetNodeConfig("text-twin", "http://192.0.2.10:11434/v1", "other-m", "worker", "standard"), Vision("off")));

        Assert.False(NodeVisionMode.IsTurnedOffAt(Options(store).Nodes, new Uri("http://192.0.2.10:11434/")));
    }

    [Fact]
    public void An_address_with_a_vision_machine_that_is_on_is_not_refused_even_if_another_machine_there_is_off()
    {
        FleetConfigStore store = ConfigStore();
        store.Save(WithNodes(store, Hub(), Vision("off"), new FleetNodeConfig("vision-two", "http://192.0.2.10:11434/v1", "vision-m", "vision", Vision: true, VisionMode: "always")));

        Assert.False(NodeVisionMode.IsTurnedOffAt(Options(store).Nodes, new Uri("http://192.0.2.10:11434/")));
    }

    [Fact]
    public void An_address_no_machine_uses_is_not_refused()
    {
        FleetConfigStore store = ConfigStore();
        store.Save(WithNodes(store, Hub(), Worker(), Vision("off")));
        IReadOnlyList<FleetNodeDefinition> nodes = Options(store).Nodes;

        Assert.False(NodeVisionMode.IsTurnedOffAt(nodes, new Uri("http://192.0.2.10:11435/")));
        Assert.False(NodeVisionMode.IsTurnedOffAt(nodes, new Uri("http://192.0.2.99:11434/")));
        Assert.False(NodeVisionMode.IsTurnedOffAt(nodes, new Uri("http://192.0.2.20:11434/")));
    }
}
