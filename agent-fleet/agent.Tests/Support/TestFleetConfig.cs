using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>
/// Opens the fleet config store that the tests read from a config file in their scratch folder.
/// </summary>
internal static class TestFleetConfig
{
    /// <summary>
    /// Returns a config store that reads the file at the given path. When JSON is given, the file is written first.
    /// </summary>
    public static FleetConfigStore Open(string path, string? json = null)
    {
        if (json is not null)
        {
            File.WriteAllText(path, json);
        }

        return new FleetConfigStore(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = path })
            .Build());
    }
}
