using System.Text.Json;

namespace AgentFleet.Tests;

public sealed partial class WebFetchAllowListTests
{
    [Fact]
    public void Saving_and_reloading_writes_the_camel_case_names()
    {
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config(["docs.example.com"], ["internal.example.test"]), CamelCase)
            .Replace("\"allowedHosts\"", "\"AllowedHosts\"")
            .Replace("\"webFetch\"", "\"WEBFETCH\""));
        FleetConfigStore store = Open();
        store.Save(store.Current);
        string saved = File.ReadAllText(ConfigPath);
        Assert.Contains("\"allowedHosts\"", saved);
        Assert.Contains("\"allowedInternalHosts\"", saved);
        Assert.Contains("\"webFetch\"", saved);
        Assert.DoesNotContain("AllowedHosts", saved);
        Assert.Equal(["docs.example.com"], Open().Current.WebFetchAllowedHosts);
    }

    [Fact]
    public void A_null_entry_in_the_list_file_is_refused_on_load()
    {
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config(["docs.example.com"]), CamelCase)
            .Replace("[\"docs.example.com\"]", "[null]"));
        Assert.Throws<InvalidOperationException>(() => Open());
    }

    [Fact]
    public void A_list_saved_with_web_fetch_switched_off_is_kept()
    {
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config(["docs.example.com"]), CamelCase)
            .Replace("\"enabled\":true", "\"enabled\":false"));
        FleetConfigStore store = Open();
        Assert.Equal(["docs.example.com"], store.Current.WebFetchAllowedHosts);
        store.Save(store.Current);
        Assert.Equal(["docs.example.com"], Open().Current.WebFetchAllowedHosts);
    }

    [Fact]
    public void Merging_tool_switches_keeps_the_web_fetch_entry_whole()
    {
        var webFetch = new FleetToolConfig(true, ["internal.example.test"], ["docs.example.com"]);
        Dictionary<string, FleetToolConfig>? merged = FleetConfigStore.MergeToolSwitches(
            new Dictionary<string, FleetToolConfig> { ["webFetch"] = webFetch, ["read_file"] = new(true) },
            new Dictionary<string, bool> { ["web_fetch"] = false, ["read_file"] = false, ["webFetch"] = false });

        Assert.NotNull(merged);
        Assert.Same(webFetch, merged["webFetch"]);
        Assert.Equal(["docs.example.com"], merged["webFetch"].AllowedHosts);
        Assert.Equal(["internal.example.test"], merged["webFetch"].AllowedInternalHosts);
        Assert.Equal(new FleetToolConfig(false), merged["web_fetch"]);
        Assert.Equal(new FleetToolConfig(false), merged["read_file"]);
    }

    [Fact]
    public void Merging_tool_switches_creates_tools_missing_from_the_current_config()
    {
        Dictionary<string, FleetToolConfig>? merged = FleetConfigStore.MergeToolSwitches(
            new Dictionary<string, FleetToolConfig>(),
            new Dictionary<string, bool> { ["web_search"] = true, ["webFetch"] = false });

        Assert.NotNull(merged);
        Assert.Equal(new FleetToolConfig(true), merged["web_search"]);
        Assert.Equal(new FleetToolConfig(false), merged["webFetch"]);
    }

    [Fact]
    public void Merging_tool_switches_without_a_request_changes_nothing()
    {
        var current = new Dictionary<string, FleetToolConfig> { ["webFetch"] = new(true, AllowedHosts: ["docs.example.com"]) };
        Assert.Null(FleetConfigStore.MergeToolSwitches(current, null));
        Assert.Null(FleetConfigStore.MergeToolSwitches(current, new Dictionary<string, bool>()));
    }

    [Fact]
    public void Saving_merged_tool_switches_keeps_both_lists()
    {
        Open().Save(Config(["docs.example.com"], ["internal.example.test"]));
        FleetConfigStore store = Open();
        FleetConfig current = store.Current;
        Dictionary<string, FleetToolConfig>? merged = FleetConfigStore.MergeToolSwitches(current.Tools,
            new Dictionary<string, bool> { ["web_fetch"] = false });
        store.Save(current with { Tools = merged! });

        FleetConfig reloaded = Open().Current;
        Assert.Equal(["docs.example.com"], reloaded.WebFetchAllowedHosts);
        Assert.Equal(["internal.example.test"], reloaded.WebFetchAllowedInternalHosts);
        Assert.Equal(["docs.example.com"], reloaded.Tools["webFetch"].AllowedHosts);
    }
}
