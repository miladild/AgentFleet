using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed partial class WebFetchTests
{
    [Fact]
    public void Allowed_internal_hosts_are_normalized_and_bad_entries_are_rejected()
    {
        Assert.Equal(
            ["192.168.1.10", "docs.example.test"],
            WebFetchPolicy.NormalizeAllowedInternalHosts([" Docs.Example.Test. ", "192.168.1.10", "docs.example.test"]));
        Assert.Throws<InvalidOperationException>(() => WebFetchPolicy.NormalizeAllowedInternalHosts(["https://docs.example.test/path"]));
    }

    [Fact]
    public void The_config_loads_normalizes_and_saves_the_web_fetch_exception_list()
    {
        string path = Path.Combine(_directory, "fleet.config.json");
        File.WriteAllText(path,
            "{\"triageModel\":\"triage\",\"mode\":\"conservative\",\"planModeEnabled\":false," +
            "\"nodes\":[{\"name\":\"hub\",\"url\":\"http://192.0.2.80:11434/v1\",\"model\":\"m\",\"purpose\":\"local\",\"fallback\":true}]," +
            "\"tools\":{\"webFetch\":{\"allowedInternalHosts\":[\"Docs.Example.Test.\",\"192.168.1.10\"]}}}");
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = path })
            .Build();

        FleetConfigStore store = new(configuration);
        FleetConfig config = store.Current;

        Assert.Equal(["192.168.1.10", "docs.example.test"], config.WebFetchAllowedInternalHosts);
        store.Save(config);
        Assert.Contains("\"webFetch\"", File.ReadAllText(path));
        Assert.Contains("\"docs.example.test\"", File.ReadAllText(path));
    }
}
