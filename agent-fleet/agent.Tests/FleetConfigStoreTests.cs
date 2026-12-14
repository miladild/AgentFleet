using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

// Loading and validating the config file: node shape, workspaces, tiers, vision and the example file.
// FleetConfigStoreTests.Saving.cs covers saves, versions and context patches; FleetConfigStoreTests.ChatApprovals.cs the approval levels.
public sealed partial class FleetConfigStoreTests : IDisposable
{
    private readonly ScratchFolder _dir = new("fleet-cfg-tests-");


    public void Dispose() => _dir.Dispose();

    private string ConfigPath => Path.Combine(_dir, "fleet.config.json");

    private FleetConfigStore Open(Action<string, string>? replaceFile = null) =>
        new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = ConfigPath })
            .Build(), replaceFile);

    private void WriteConfig(string nodesJson) =>
        File.WriteAllText(
            ConfigPath,
            "{\"triageModel\":\"t\",\"mode\":\"conservative\",\"planModeEnabled\":false,\"nodes\":" + nodesJson + ",\"tools\":{}}");

    // Copies the example file shipped in the repository, found by walking up from the test binary.
    private void CopyExampleConfig()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "fleet.config.example.json")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        Assert.NotNull(directory);
        File.Copy(Path.Combine(directory, "fleet.config.example.json"), ConfigPath);
    }

    [Fact]
    public void First_run_seeds_one_generic_local_node()
    {
        FleetConfig config = Open().Current;

        FleetNodeConfig node = Assert.Single(config.Nodes);
        Assert.Equal("hub", node.Name);
        Assert.Contains("127.0.0.1", node.Url);
        Assert.True(node.Fallback);
        Assert.Equal(FleetTiers.Heavy, node.Tier);
        Assert.Equal("off", node.Caveman);
        Assert.Equal("off", node.Ponytail);
        Assert.True(File.Exists(ConfigPath));
        Assert.DoesNotContain("192.168.", File.ReadAllText(ConfigPath));
    }

    [Fact]
    public void A_file_without_a_tools_section_loads_with_every_tool_on()
    {
        File.WriteAllText(
            ConfigPath,
            """{"triageModel":"t","mode":"conservative","planModeEnabled":false,"nodes":[{"name":"hub","url":"http://127.0.0.1:11434/v1","model":"m","purpose":"local"}]}""");

        FleetConfig config = Open().Current;

        Assert.Empty(config.Tools);
        Assert.True(config.IsToolEnabled("read_file"));
    }

    [Fact]
    public void Worker_workspace_round_trips_with_a_pinned_host_key()
    {
        WriteConfig("""[{"name":"hub","url":"http://127.0.0.1:11434/v1","model":"m","purpose":"local","tier":"heavy","fallback":true},{"name":"worker","url":"http://192.0.2.30:11434/v1","model":"m","purpose":"worker","tier":"standard","workspace":{"host":"192.0.2.30","user":"agentfleet","keyPath":"C:/fleet-test/worker-key","hostKey":"SHA256:known","root":"/home/agentfleet/workspaces","platform":"linux","port":22}}]""");

        FleetConfig config = Open().Current;
        FleetWorkerWorkspaceConfig workspace = Assert.Single(config.Nodes, node => node.Name == "worker").Workspace!;
        Assert.Equal("agentfleet", workspace.User);
        Assert.Equal("SHA256:known", workspace.HostKey);

        FleetConfig reopened = Open().Current;
        Assert.Equal(workspace, Assert.Single(reopened.Nodes, node => node.Name == "worker").Workspace);
    }

    [Fact]
    public void The_hub_cannot_be_configured_as_a_worker_workspace()
    {
        WriteConfig("""[{"name":"hub","url":"http://127.0.0.1:11434/v1","model":"m","purpose":"local","tier":"heavy","fallback":true,"workspace":{"host":"127.0.0.1","user":"agentfleet","keyPath":"C:/keys/worker","hostKey":"SHA256:known","root":"/home/agentfleet/workspaces","platform":"linux","port":22}}]""");

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => Open());
        Assert.Contains("cannot host a worker plan workspace", exception.Message);
    }

    [Fact]
    public void Worker_workspace_requires_a_pinned_host_key()
    {
        WriteConfig("""[{"name":"hub","url":"http://127.0.0.1:11434/v1","model":"m","purpose":"local","tier":"heavy","fallback":true},{"name":"worker","url":"http://192.0.2.30:11434/v1","model":"m","purpose":"worker","tier":"standard","workspace":{"host":"192.0.2.30","user":"agentfleet","keyPath":"C:/fleet-test/worker-key","root":"relative/workspaces","platform":"linux","port":22}}]""");

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => Open());
        Assert.Contains("pinned SHA256 host key", exception.Message);
    }

    [Fact]
    public void Worker_workspace_root_must_be_absolute_for_its_platform()
    {
        WriteConfig("""[{"name":"hub","url":"http://127.0.0.1:11434/v1","model":"m","purpose":"local","tier":"heavy","fallback":true},{"name":"worker","url":"http://192.0.2.30:11434/v1","model":"m","purpose":"worker","tier":"standard","workspace":{"host":"192.0.2.30","user":"agentfleet","keyPath":"C:/fleet-test/worker-key","hostKey":"SHA256:known","root":"relative/workspaces","platform":"linux","port":22}}]""");

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => Open());
        Assert.Contains("absolute linux path", exception.Message);
    }

    [Fact]
    public void The_example_config_shipped_in_the_repo_loads_and_validates()
    {
        CopyExampleConfig();

        FleetConfig config = Open().Current;

        Assert.Equal(4, config.Nodes.Count);
        Assert.Equal("hub", Assert.Single(config.Nodes, node => node.Fallback).Name);
        Assert.Contains(config.Nodes, node => node.Vision);
        Assert.Equal("auto", config.Sandbox?.Mode);
        Assert.Contains("microsoft-learn", config.McpServerMap.Keys);
    }

    [Fact]
    public void The_example_config_has_a_model_fit_tool_that_asks_llmfit_about_one_machine_and_one_model()
    {
        CopyExampleConfig();

        FleetCustomToolConfig tool = Open().Current.CustomToolMap["model_fit"];

        Assert.True(tool.ReadOnly);
        var all = new Dictionary<string, string?>
        {
            ["vram"] = "16G", ["ram"] = "64G", ["cores"] = "32", ["model"] = "Qwen/Qwen3-Coder-30B-A3B-Instruct", ["context"] = "16384", ["quant"] = "Q4_K_M"
        };
        (string program, IReadOnlyList<string> arguments, _, string? error) = CustomToolRunner.Prepare(tool, all);
        Assert.Null(error);
        Assert.Equal("llmfit", program);
        Assert.Equal(["--memory=16G", "--ram=64G", "--cpu-cores=32", "plan", "Qwen/Qwen3-Coder-30B-A3B-Instruct", "--context=16384", "--quant=Q4_K_M", "--json"], arguments);

        // Only the model and the context are required (llmfit plan refuses to run without a context): a machine whose numbers are
        // unknown is scored as the host, and the optional options drop out.
        (_, IReadOnlyList<string> required, _, string? requiredError) = CustomToolRunner.Prepare(tool,
            new Dictionary<string, string?> { ["model"] = "Qwen/Qwen3-Coder-30B-A3B-Instruct", ["context"] = "8192" });
        Assert.Null(requiredError);
        Assert.Equal(["plan", "Qwen/Qwen3-Coder-30B-A3B-Instruct", "--context=8192", "--json"], required);
        Assert.StartsWith("Error: context is required", CustomToolRunner.Prepare(tool, new Dictionary<string, string?> { ["model"] = "x" }).Error);
    }

    [Theory]
    [InlineData("http://192.0.2.20:11434", "http://192.0.2.20:11434/v1")]
    [InlineData("http://host:11434/", "http://host:11434/v1")]
    [InlineData("  http://host:11434  ", "http://host:11434/v1")]
    [InlineData("http://host:11434/v1", "http://host:11434/v1")]
    [InlineData("https://gpu.example.com/v1/", "https://gpu.example.com/v1/")]
    public void The_v1_suffix_is_added_when_a_node_address_leaves_it_out(string written, string expected)
    {
        WriteConfig("[{\"name\":\"a\",\"url\":\"" + written + "\",\"model\":\"m\",\"purpose\":\"\"}]");

        Assert.Equal(expected, Assert.Single(Open().Current.Nodes).Url);
    }

    [Fact]
    public void A_node_address_with_some_other_path_is_refused_at_save_time_not_at_startup()
    {
        WriteConfig("""[{"name":"a","url":"http://h:1/api","model":"m","purpose":""}]""");

        var exception = Assert.Throws<InvalidOperationException>(() => Open());

        Assert.Contains("/v1", exception.Message);
    }

    [Fact]
    public void A_config_without_tiers_or_a_fallback_gets_defaults()
    {
        WriteConfig("""[{"name":"a","url":"http://h:1/v1","model":"m","purpose":""},{"name":"b","url":"http://h:2/v1","model":"m","purpose":""}]""");

        FleetConfig config = Open().Current;

        Assert.All(config.Nodes, node => Assert.Equal(FleetTiers.Standard, node.Tier));
        Assert.Equal("a", Assert.Single(config.Nodes, node => node.Fallback).Name);
    }

    [Fact]
    public void Machine_style_levels_normalize_persist_and_reach_the_node_prompt()
    {
        WriteConfig("""[{"name":"a","url":"http://h:1/v1","model":"m","purpose":"","caveman":"FULL","ponytail":"lite"}]""");

        FleetConfigStore store = Open();
        FleetNodeConfig savedNode = Assert.Single(store.Current.Nodes);
        FleetNodeDefinition node = Assert.Single(FleetOptions.Load(new ConfigurationBuilder().Build(), store).Nodes);
        string prompt = Assert.IsType<string>(AgentStylePrompt.Build(node));

        Assert.Equal("full", savedNode.Caveman);
        Assert.Equal("lite", savedNode.Ponytail);
        Assert.Contains("Caveman full", prompt);
        Assert.Contains("Ponytail lite", prompt);

        FleetConfig reopened = Open().Current;
        Assert.Equal("full", Assert.Single(reopened.Nodes).Caveman);
        Assert.Equal("lite", Assert.Single(reopened.Nodes).Ponytail);
    }

    [Fact]
    public void The_first_heavy_node_becomes_the_fallback_when_none_is_marked()
    {
        WriteConfig("""[{"name":"a","url":"http://h:1/v1","model":"m","purpose":"","tier":"light"},{"name":"b","url":"http://h:2/v1","model":"m","purpose":"","tier":"heavy"}]""");

        Assert.Equal("b", Assert.Single(Open().Current.Nodes, node => node.Fallback).Name);
    }

    [Fact]
    public void Vision_nodes_carry_no_tier_and_never_become_the_fallback()
    {
        WriteConfig("""[{"name":"eyes","url":"http://h:1/v1","model":"m","purpose":"","vision":true,"fallback":true},{"name":"text","url":"http://h:2/v1","model":"m","purpose":""}]""");

        FleetConfig config = Open().Current;

        FleetNodeConfig eyes = config.Nodes.Single(node => node.Name == "eyes");
        Assert.Null(eyes.Tier);
        Assert.False(eyes.Fallback);
        Assert.True(config.Nodes.Single(node => node.Name == "text").Fallback);
    }

    [Theory]
    [InlineData("""[{"name":"My PC!","url":"http://h:1/v1","model":"m","purpose":""}]""", "invalid")]
    [InlineData("""[{"name":"a","url":"http://h:1/v1","model":"m","purpose":""},{"name":"a","url":"http://h:2/v1","model":"m","purpose":""}]""", "more than once")]
    [InlineData("""[{"name":"a","url":"not a url","model":"m","purpose":""}]""", "invalid URL")]
    [InlineData("""[{"name":"a","url":"http://h:1/v1","model":"","purpose":""}]""", "must have a model")]
    [InlineData("""[{"name":"a","url":"http://h:1/v1","model":"m","purpose":"","tier":"huge"}]""", "tier")]
    [InlineData("""[{"name":"a","url":"http://h:1/v1","model":"m","purpose":"","caveman":"brief"}]""", "caveman")]
    [InlineData("""[{"name":"a","url":"http://h:1/v1","model":"m","purpose":"","ponytail":"maximum"}]""", "ponytail")]
    [InlineData("""[{"name":"a","url":"http://h:1/v1","model":"m","purpose":"","fallback":true},{"name":"b","url":"http://h:2/v1","model":"m","purpose":"","fallback":true}]""", "Exactly one node")]
    [InlineData("""[{"name":"eyes","url":"http://h:1/v1","model":"m","purpose":"","vision":true}]""", "at least one text node")]
    [InlineData("[]", "at least one text node")]
    public void Invalid_configs_are_refused_with_a_clear_message(string nodesJson, string expected)
    {
        WriteConfig(nodesJson);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => Open());

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void A_tool_missing_from_the_file_counts_as_enabled()
    {
        Assert.True(Open().Current.IsToolEnabled("something_added_later"));
    }
}
