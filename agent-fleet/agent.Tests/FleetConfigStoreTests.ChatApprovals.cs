using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentFleet.Tests;

public sealed partial class FleetConfigStoreTests
{
    // Replaces the approvals block of the file on disk with the given JSON, under the given property name.
    private void WriteApprovalsBlock(string block, string propertyName = "chatApprovals")
    {
        var document = JsonNode.Parse(File.ReadAllText(ConfigPath))!.AsObject();
        document[propertyName] = JsonNode.Parse(block);
        File.WriteAllText(ConfigPath, document.ToJsonString());
    }

    [Fact]
    public void Chat_approvals_default_to_risky_so_commands_ask_even_without_a_block()
    {
        FleetConfig config = Open().Current;

        Assert.Null(config.ChatApprovals);
        Assert.True(config.ChatApprovalSettings.Enabled);
        Assert.Equal("risky", config.ChatApprovalSettings.Mode);
        Assert.Equal(240, config.ChatApprovalSettings.TimeoutSeconds);
    }

    [Theory]
    [InlineData(5, 30)]
    [InlineData(240, 240)]
    [InlineData(900, 280)]
    public void The_chat_approval_wait_is_kept_between_30_and_280_seconds(int written, int expected)
    {
        File.WriteAllText(
            ConfigPath,
            "{\"triageModel\":\"t\",\"mode\":\"conservative\",\"planModeEnabled\":false,\"nodes\":[{\"name\":\"hub\",\"url\":\"http://127.0.0.1:11434/v1\",\"model\":\"m\",\"purpose\":\"local\",\"tier\":\"heavy\",\"fallback\":true}],\"tools\":{},\"chatApprovals\":{\"enabled\":true,\"timeoutSeconds\":" + written + "}}");

        FleetChatApprovalConfig settings = Open().Current.ChatApprovalSettings;

        Assert.True(settings.Enabled);
        Assert.Equal(expected, settings.TimeoutSeconds);
    }

    [Fact]
    public void A_saved_chat_approval_setting_is_kept_on_reopen()
    {
        FleetConfigStore store = Open();

        store.Save(store.Current with { ChatApprovals = new FleetChatApprovalConfig(Enabled: true, TimeoutSeconds: 120) });

        Assert.Equal(new FleetChatApprovalConfig(Enabled: true, TimeoutSeconds: 120, Mode: "all"), Open().Current.ChatApprovals);
    }

    [Theory]
    [InlineData("{\"enabled\":true}", "all")]
    [InlineData("{\"enabled\":false}", "off")]
    [InlineData("{}", "risky")]
    [InlineData("{\"mode\":\"risky\",\"enabled\":false}", "risky")]
    [InlineData("{\"mode\":\"off\",\"enabled\":true}", "off")]
    [InlineData("{\"mode\":\"unknown\",\"enabled\":false}", "all")]
    [InlineData("{\"timeoutSeconds\":60}", "risky")]
    [InlineData("{\"timeoutSeconds\":60,\"enabled\":false}", "off")]
    [InlineData("{\"timeoutSeconds\":60,\"enabled\":true}", "all")]
    public void Chat_approval_levels_resolve_without_weakening_unknown_values(string block, string expected)
    {
        Open();
        WriteApprovalsBlock(block);
        var settings = Open().Current.ChatApprovalSettings;
        Assert.Equal(expected, settings.Mode);
        Assert.Equal(expected != "off", settings.Enabled);
    }

    [Theory]
    [InlineData("{\"Mode\":\"all\"}", "all")]
    [InlineData("{\"Mode\":\"off\"}", "off")]
    [InlineData("{\"ENABLED\":true}", "all")]
    public void Property_names_in_the_approvals_block_are_read_without_regard_to_case(string block, string expected)
    {
        Open();
        WriteApprovalsBlock(block, propertyName: "ChatApprovals");
        Assert.Equal(expected, Open().Current.ChatApprovalSettings.Mode);
    }

    [Fact]
    public void Saving_and_reloading_the_approvals_block_writes_camel_case_names()
    {
        var store = Open();
        store.Save(store.Current with { ChatApprovals = new FleetChatApprovalConfig(Mode: "all", TimeoutSeconds: 90) });
        string saved = File.ReadAllText(ConfigPath);
        Assert.Contains("\"chatApprovals\"", saved);
        Assert.Contains("\"timeoutSeconds\"", saved);
        Assert.DoesNotContain("TimeoutSeconds", saved);
        Assert.Equal("all", Open().Current.ChatApprovalSettings.Mode);
    }

    [Theory]
    [InlineData("off", true)]
    [InlineData("risky", false)]
    [InlineData("all", false)]
    public void Saving_an_approval_level_writes_consistent_legacy_enabled(string mode, bool enabled)
    {
        var store = Open();
        store.Save(store.Current with { ChatApprovals = new FleetChatApprovalConfig(enabled, Mode: mode) });
        var block = JsonNode.Parse(File.ReadAllText(ConfigPath))!["chatApprovals"]!;
        Assert.Equal(mode, block["mode"]!.GetValue<string>());
        Assert.Equal(mode != "off", block["enabled"]!.GetValue<bool>());
        Assert.Equal(mode, Open().Current.ChatApprovalSettings.Mode);
    }

    [Fact]
    public void An_unknown_approval_level_is_a_bad_request_and_cannot_change_the_file()
    {
        // The save endpoint turns this exception into a 400 with its message; the store must leave the file as it was.
        var store = Open();
        byte[] before = File.ReadAllBytes(ConfigPath);
        var error = Assert.Throws<InvalidOperationException>(() => store.Save(store.Current with { ChatApprovals = new FleetChatApprovalConfig(Mode: "unknown") }));
        Assert.Equal(FleetChatApprovalConfig.InvalidModeMessage, error.Message);
        Assert.Equal(before, File.ReadAllBytes(ConfigPath));
    }

    [Fact]
    public void The_settings_used_by_config_responses_serialize_the_resolved_missing_block_level()
    {
        var config = Open().Current;
        Assert.Null(config.ChatApprovals);
        var json = JsonSerializer.SerializeToNode(config.ChatApprovalSettings, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
        Assert.Equal("risky", json["mode"]!.GetValue<string>());
        Assert.True(json["enabled"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("Risky", "risky")]
    [InlineData("OFF", "off")]
    [InlineData("All", "all")]
    public void Chat_approval_levels_in_capitals_are_read_as_their_level(string mode, string expected)
    {
        Open();
        WriteApprovalsBlock($"{{\"mode\":\"{mode}\"}}");
        var settings = Open().Current.ChatApprovalSettings;
        Assert.Equal(expected, settings.Mode);
        Assert.Equal(expected != "off", settings.Enabled);
    }

    [Fact]
    public void Saving_only_the_wait_keeps_the_level_the_file_has()
    {
        var store = Open();
        store.Save(store.Current with { ChatApprovals = new FleetChatApprovalConfig(Mode: "risky") });
        FleetChatApprovalConfig current = store.Current.ChatApprovalSettings;
        store.Save(store.Current with { ChatApprovals = current with { TimeoutSeconds = 60 } });
        FleetChatApprovalConfig reread = Open().Current.ChatApprovalSettings;
        Assert.Equal("risky", reread.Mode);
        Assert.Equal(60, reread.TimeoutSeconds);
    }

    [Theory]
    [InlineData("Risky", "risky")]
    [InlineData("OFF", "off")]
    [InlineData("All", "all")]
    public void Saving_a_level_in_capitals_is_accepted_and_written_in_lower_case(string mode, string expected)
    {
        var store = Open();
        store.Save(store.Current with { ChatApprovals = new FleetChatApprovalConfig(Mode: mode) });
        var block = JsonNode.Parse(File.ReadAllText(ConfigPath))!["chatApprovals"]!;
        Assert.Equal(expected, block["mode"]!.GetValue<string>());
        Assert.Equal(expected != "off", block["enabled"]!.GetValue<bool>());
    }
}
