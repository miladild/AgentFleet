using System.Text.Json;

namespace AgentFleet.Tests;

public sealed partial class WebFetchAllowListTests
{
    [Fact]
    public void Loading_saving_and_reloading_keeps_and_normalizes_the_list()
    {
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config([" Docs.Example.COM. ", "*.Example.COM", "docs.example.com"]),
            CamelCase));
        FleetConfigStore store = Open();
        Assert.Equal(["*.example.com", "docs.example.com"], store.Current.WebFetchAllowedHosts);
        store.Save(store.Current with { Tools = new Dictionary<string, FleetToolConfig> { ["webFetch"] = new(true, AllowedHosts: [" NEXT.Example.COM. "]) } });
        Assert.Equal(["next.example.com"], Open().Current.WebFetchAllowedHosts);
    }

    [Fact]
    public void A_null_list_is_omitted_from_json()
    {
        string json = JsonSerializer.Serialize(new FleetToolConfig(true),
            CamelCase);
        Assert.DoesNotContain("allowedHosts", json);
    }

    [Fact]
    public void Invalid_lists_are_refused_on_load_and_save_without_replacing_the_config()
    {
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config(["https://docs.example.com"]),
            CamelCase));
        Assert.Throws<InvalidOperationException>(() => Open());
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(Config([]),
            CamelCase));
        FleetConfigStore store = Open();
        byte[] before = File.ReadAllBytes(ConfigPath);
        Assert.Throws<InvalidOperationException>(() => store.Save(Config(["*"])));
        Assert.Equal(before, File.ReadAllBytes(ConfigPath));
    }
}
