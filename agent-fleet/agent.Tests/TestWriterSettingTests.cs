using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>
/// The plan.testWriterNode setting: "auto", "step" or a node name, with FleetPlanConfig.DefaultTestWriter when it is not set; old
/// configs without it still load; unknown words are refused; and the config API reads and saves it, null meaning automatic.
/// </summary>
public sealed class TestWriterSettingTests : IDisposable
{
    private readonly ScratchFolder _dir = new("test-writer-setting-tests-");

    private string ConfigPath => Path.Combine(_dir, "fleet.config.json");

    public void Dispose() => _dir.Dispose();

    private FleetConfigStore Open() =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = ConfigPath }).Build());

    private static FleetConfig Fleet(string mode, string? writer) =>
        new("t", mode, false,
            [new FleetNodeConfig("hub", "http://hub.example.test/v1", "m", "hub", FleetTiers.Heavy, Fallback: true),
             new FleetNodeConfig("worker", "http://worker.example.test/v1", "m", "worker", FleetTiers.Standard),
             new FleetNodeConfig("big", "http://big.example.test/v1", "m", "big", FleetTiers.Heavy),
             new FleetNodeConfig("eyes", "http://eyes.example.test/v1", "m", "eyes", Vision: true)],
            new Dictionary<string, FleetToolConfig>(), Plan: writer is null ? null : new FleetPlanConfig(writer));

    private void WriteConfig(FleetConfig config) =>
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(config, JsonSerializerOptions.Web));

    [Fact]
    public void The_default_test_writer_is_automatic()
    {
        Assert.Equal("auto", FleetPlanConfig.DefaultTestWriter);
        Assert.Equal(new TestWriterChoice(TestWriterKind.Auto, null, "default"), TestWriterChoice.Resolve(null));
        Assert.Equal(new TestWriterChoice(TestWriterKind.Auto, null, "default"), TestWriterChoice.Resolve("  "));
    }

    [Theory]
    [InlineData("auto", "Auto", null, "auto (setting)")]
    [InlineData("Auto", "Auto", null, "auto (setting)")]
    [InlineData("step", "Step", null, "step (setting)")]
    [InlineData(" STEP ", "Step", null, "step (setting)")]
    [InlineData("big", "Node", "big", "big (setting)")]
    public void A_set_test_writer_is_parsed_and_described_as_a_setting(string setting, string kind, string? node, string described)
    {
        TestWriterChoice choice = TestWriterChoice.Resolve(setting);
        Assert.Equal(kind, choice.Kind.ToString());
        Assert.Equal(node, choice.Node);
        Assert.Equal(described, choice.Describe());
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("step")]
    [InlineData("big")]
    [InlineData("worker")]
    public void Words_and_configured_text_nodes_are_accepted_on_load(string writer)
    {
        WriteConfig(Fleet("conservative", writer));
        Assert.Equal(writer, Open().Current.Plan!.TestWriterNode);
    }

    [Theory]
    [InlineData("automatic")]
    [InlineData("eyes")]
    [InlineData("nobody")]
    public void Unknown_words_and_vision_nodes_are_refused_with_the_choices(string writer)
    {
        WriteConfig(Fleet("conservative", writer));
        string message = Assert.Throws<InvalidOperationException>(Open).Message;
        Assert.Contains($"plan.testWriterNode '{writer}'", message);
        Assert.Contains("\"auto\", \"step\" or the name of a configured non-vision node", message);
    }

    [Fact]
    public void An_old_config_without_the_setting_loads_and_uses_the_default()
    {
        WriteConfig(Fleet("conservative", null));
        System.Text.Json.Nodes.JsonObject file = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ConfigPath))!.AsObject();
        Assert.True(file.Remove("plan"));
        File.WriteAllText(ConfigPath, file.ToJsonString());
        FleetConfig config = Open().Current;
        Assert.Null(config.Plan?.TestWriterNode);
        Assert.Equal("auto (default)", TestWriterChoice.Resolve(config.Plan?.TestWriterNode).Describe());
    }

    [Fact]
    public void The_config_api_saves_the_setting_and_null_goes_back_to_automatic()
    {
        WriteConfig(Fleet("conservative", null));
        FleetConfigStore store = Open();

        JsonElement saved = SaveThroughApi(store, """{ "plan": { "testWriterNode": "step" } }""");
        Assert.Equal("step", saved.GetProperty("setting").GetString());
        Assert.Equal("step", saved.GetProperty("inEffect").GetProperty("value").GetString());
        Assert.Equal("setting", saved.GetProperty("inEffect").GetProperty("source").GetString());
        Assert.Equal("step", Open().Current.Plan!.TestWriterNode);

        JsonElement cleared = SaveThroughApi(store, """{ "plan": { "testWriterNode": null } }""");
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("setting").ValueKind);
        Assert.Equal("auto", cleared.GetProperty("default").GetString());
        Assert.Equal("auto", cleared.GetProperty("inEffect").GetProperty("value").GetString());
        Assert.Equal("default", cleared.GetProperty("inEffect").GetProperty("source").GetString());

        // A save that leaves the plan block out keeps the writer as it was.
        SaveThroughApi(store, """{ "plan": { "testWriterNode": "big" } }""");
        Assert.Equal("big", SaveThroughApi(store, """{ "triageModel": "t" }""").GetProperty("setting").GetString());
        Assert.Throws<InvalidOperationException>(() => SaveThroughApi(store, """{ "plan": { "testWriterNode": "eyes" } }"""));
    }

    [Fact]
    public void Heavy_steps_stay_off_the_hub_until_the_setting_is_saved()
    {
        WriteConfig(Fleet("conservative", null));
        FleetConfigStore store = Open();
        Assert.False(store.Current.Plan?.HeavyStepsOnHub ?? false);

        SaveThroughApi(store, """{ "plan": { "testWriterNode": "step", "heavyStepsOnHub": true } }""");
        Assert.True(store.Current.Plan!.HeavyStepsOnHub);
        Assert.True(Open().Current.Plan!.HeavyStepsOnHub);

        SaveThroughApi(store, """{ "plan": { "testWriterNode": "step" } }""");
        Assert.False(store.Current.Plan!.HeavyStepsOnHub);
    }

    [Theory]
    [InlineData("conservative", false)]
    [InlineData("aggressive", true)]
    public void The_config_api_says_what_automatic_picks_now(string mode, bool hubAllowed)
    {
        JsonElement payload = Json(ConfigEndpoints.TestWriterPayloadOf(Fleet(mode, null)));
        JsonElement automatic = payload.GetProperty("automatic");
        Assert.Equal("hub", automatic.GetProperty("hub").GetString());
        Assert.Equal("big", automatic.GetProperty("heavyNode").GetString());
        Assert.Equal(hubAllowed, automatic.GetProperty("hubAllowed").GetBoolean());
    }

    // A PUT /api/fleet-config body as the web UI sends it, applied as the save route applies it, answered with the testWriter block.
    private static JsonElement SaveThroughApi(FleetConfigStore store, string body)
    {
        FleetConfigUpdateRequest request = JsonSerializer.Deserialize<FleetConfigUpdateRequest>(body, JsonSerializerOptions.Web)!;
        FleetConfig updated = ConfigEndpoints.BuildUpdatedConfig(request, store.Current, null);
        Assert.True(store.TrySave(updated, null, out FleetConfig saved, out _));
        return Json(ConfigEndpoints.TestWriterPayloadOf(saved));
    }

    private static JsonElement Json(object payload) =>
        JsonDocument.Parse(JsonSerializer.Serialize(payload, JsonSerializerOptions.Web)).RootElement.Clone();
}
