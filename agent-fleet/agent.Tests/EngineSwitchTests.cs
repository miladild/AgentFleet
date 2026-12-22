namespace AgentFleet.Tests;

/// <summary>
/// Which engines a save leaves unused: only after a machine switched its engine or address, only on the computers those machines
/// pointed at, never the Ollama beside a Magnitude or Junie Local machine as a whole and never the routing model, and from an
/// Ollama only the models no machine names there any more.
/// </summary>
public sealed class EngineSwitchTests
{
    private const string Triage = "llama3.2:latest";

    private static bool OnlyLoopbackIsHere(Uri address) => address.IsLoopback;

    private static FleetNodeDefinition Node(string name, string url, string model, string? api = null, bool fallback = false,
        bool vision = false, string visionMode = NodeVisionMode.OnDemand) =>
        new(name, new Uri(url), model, "test", vision ? null : FleetTiers.Standard, vision, fallback, Api: api, VisionMode: visionMode);

    private static IReadOnlyList<EngineTarget> Targets(FleetNodeDefinition[] before, FleetNodeDefinition[] after) =>
        EngineSwitch.Targets(before, after, Triage, OnlyLoopbackIsHere);

    [Fact]
    public void Switching_this_computers_machine_from_Ollama_to_Junie_Local_unloads_its_old_model_and_keeps_Ollama_running()
    {
        FleetNodeDefinition[] before = [Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true)];
        FleetNodeDefinition[] after = [Node("hub", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie, fallback: true)];

        EngineTarget target = Assert.Single(Targets(before, after));

        Assert.Equal(NodeApi.Ollama, target.Api);
        Assert.True(target.ThisComputer);
        Assert.Equal("on this computer", target.Where);
        Assert.Equal(["qwen3:14b"], target.Models);
        Assert.Equal(new Uri("http://127.0.0.1:11434/"), target.Root);
    }

    [Fact]
    public void Switching_from_Junie_Local_to_Magnitude_turns_off_Junie_Local_and_leaves_the_Ollama_beside_them_alone()
    {
        FleetNodeDefinition[] before = [Node("hub", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie, fallback: true)];
        FleetNodeDefinition[] after = [Node("hub", "http://127.0.0.1:10100/inference/v1", "qwen3:14b", NodeApi.Magnitude, fallback: true)];

        EngineTarget target = Assert.Single(Targets(before, after));

        Assert.Equal(NodeApi.Junie, target.Api);
        Assert.Equal(new Uri("http://127.0.0.1:19239/"), target.Root);
        Assert.Empty(target.Models);
    }

    [Fact]
    public void Switching_back_from_Magnitude_to_Ollama_turns_off_Magnitude_and_unloads_nothing_from_Ollama()
    {
        FleetNodeDefinition[] before = [Node("hub", "http://127.0.0.1:10100/inference/v1", "qwen3:14b", NodeApi.Magnitude, fallback: true)];
        FleetNodeDefinition[] after = [Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true)];

        EngineTarget target = Assert.Single(Targets(before, after));

        Assert.Equal(NodeApi.Magnitude, target.Api);
        Assert.True(target.ThisComputer);
    }

    [Fact]
    public void A_save_that_changes_no_engine_or_address_turns_nothing_off_even_when_the_model_changed()
    {
        FleetNodeDefinition[] before = [Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true)];
        FleetNodeDefinition[] after = [Node("hub", "http://127.0.0.1:11434/v1", "qwen3:32b", fallback: true)];

        Assert.False(EngineSwitch.Switched(before, after));
        Assert.Empty(Targets(before, after));
    }

    [Fact]
    public void An_engine_another_machine_of_the_same_computer_still_uses_is_left_on()
    {
        FleetNodeDefinition[] before =
        [
            Node("hub", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie, fallback: true),
            Node("hub-two", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie),
        ];
        FleetNodeDefinition[] after =
        [
            Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true),
            Node("hub-two", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie),
        ];

        Assert.Empty(Targets(before, after));
    }

    [Fact]
    public void A_model_another_machine_still_names_on_the_same_Ollama_is_not_unloaded()
    {
        FleetNodeDefinition[] before =
        [
            Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true),
            Node("eyes", "http://127.0.0.1:11434/v1", "qwen3-vl:8b", vision: true),
            Node("helper", "http://localhost:11434/v1", "gemma3"),
        ];
        FleetNodeDefinition[] after =
        [
            Node("hub", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie, fallback: true),
            Node("eyes", "http://127.0.0.1:11434/v1", "qwen3-vl:8b", vision: true),
            Node("helper", "http://localhost:11434/v1", "gemma3:latest"),
        ];

        EngineTarget target = Assert.Single(Targets(before, after));

        Assert.Equal(["qwen3:14b"], target.Models);
    }

    [Fact]
    public void The_routing_model_is_never_unloaded_even_when_no_machine_names_it_any_more()
    {
        FleetNodeDefinition[] before =
        [
            Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true),
            Node("tiny", "http://127.0.0.1:11434/v1", "llama3.2"),
        ];
        FleetNodeDefinition[] after =
        [
            Node("hub", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie, fallback: true),
            Node("tiny", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie),
        ];

        EngineTarget target = Assert.Single(Targets(before, after));

        Assert.Equal(["qwen3:14b"], target.Models);
    }

    [Fact]
    public void A_machine_on_another_computer_is_named_by_its_machine_and_not_by_its_address()
    {
        FleetNodeDefinition[] before =
        [
            Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true),
            Node("gpu-box", "http://192.0.2.10:19239/v1", "Qwen4-35B", NodeApi.Junie),
        ];
        FleetNodeDefinition[] after =
        [
            Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true),
            Node("gpu-box", "http://192.0.2.10:10100/inference/v1", "qwen3:14b", NodeApi.Magnitude),
        ];

        EngineTarget target = Assert.Single(Targets(before, after));

        Assert.Equal(NodeApi.Junie, target.Api);
        Assert.False(target.ThisComputer);
        Assert.Equal("on machine \"gpu-box\"", target.Where);
        Assert.DoesNotContain("192.0.2.10", target.Where, StringComparison.Ordinal);
    }

    [Fact]
    public void Engines_on_computers_no_switched_machine_points_at_are_left_alone()
    {
        FleetNodeDefinition[] before =
        [
            Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true),
            Node("gpu-box", "http://192.0.2.10:19239/v1", "Qwen4-35B", NodeApi.Junie),
        ];
        FleetNodeDefinition[] after =
        [
            Node("hub", "http://127.0.0.1:10100/inference/v1", "qwen3:14b", NodeApi.Magnitude, fallback: true),
        ];

        EngineTarget target = Assert.Single(Targets(before, after));

        Assert.Equal(NodeApi.Ollama, target.Api);
        Assert.True(target.ThisComputer);
    }

    [Fact]
    public void Every_address_of_this_computer_counts_as_one_computer()
    {
        FleetNodeDefinition[] before =
        [
            Node("hub", "http://localhost:19239/v1", "Qwen4-35B", NodeApi.Junie, fallback: true),
            Node("other", "http://127.0.0.1:10100/inference/v1", "qwen3:14b", NodeApi.Magnitude),
        ];
        FleetNodeDefinition[] after =
        [
            Node("hub", "http://localhost:11434/v1", "qwen3:14b", fallback: true),
            Node("other", "http://127.0.0.1:10100/inference/v1", "qwen3:14b", NodeApi.Magnitude),
        ];

        IReadOnlyList<EngineTarget> targets = EngineSwitch.Targets(before, after, Triage,
            address => address.IsLoopback || address.Host == "localhost");

        EngineTarget target = Assert.Single(targets);
        Assert.Equal(NodeApi.Junie, target.Api);
    }

    [Fact]
    public void A_machine_turned_off_by_its_setting_uses_no_engine()
    {
        FleetNodeDefinition[] before =
        [
            Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b", fallback: true),
            Node("eyes", "http://127.0.0.1:11434/v1", "qwen3-vl:8b", vision: true),
        ];
        FleetNodeDefinition[] after =
        [
            Node("hub", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie, fallback: true),
            Node("eyes", "http://127.0.0.1:11434/v1", "qwen3-vl:8b", vision: true, visionMode: NodeVisionMode.Off),
        ];

        EngineTarget target = Assert.Single(Targets(before, after));

        Assert.Equal(["qwen3:14b", "qwen3-vl:8b"], target.Models);
    }

    [Fact]
    public void An_OpenAI_compatible_server_no_machine_uses_any_more_is_listed_so_the_owner_is_told()
    {
        FleetNodeDefinition[] before = [Node("hub", "http://127.0.0.1:1234/v1", "local-model", NodeApi.OpenAi, fallback: true)];
        FleetNodeDefinition[] after = [Node("hub", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie, fallback: true)];

        EngineTarget target = Assert.Single(Targets(before, after));

        Assert.Equal(NodeApi.OpenAi, target.Api);
    }

    [Theory]
    [InlineData("gemma3", "gemma3:latest", true)]
    [InlineData("Qwen3:14B", "qwen3:14b", true)]
    [InlineData("qwen3:14b", "qwen3:32b", false)]
    [InlineData(null, "qwen3:14b", false)]
    public void A_model_named_without_a_tag_is_the_latest_one(string? first, string second, bool same) =>
        Assert.Equal(same, EngineSwitch.SameModel(first, second));
}
