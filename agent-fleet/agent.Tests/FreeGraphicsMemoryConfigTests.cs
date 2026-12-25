using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

/// <summary>A machine's freeGraphicsMemoryMiB: read from the file, handed to the graphics-card guard, checked, and kept by a save from the web UI.</summary>
public sealed class FreeGraphicsMemoryConfigTests
{
    private static IConfiguration ConfigFile(ScratchFolder folder, int needed) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FLEET_CONFIG_PATH"] = folder.WriteFile("fleet.config.json",
                """{"triageModel":"t","mode":"conservative","planModeEnabled":false,"tools":{},"nodes":[{"name":"hub","url":"http://127.0.0.1:8080/v1","model":"m","purpose":"local","tier":"heavy","fallback":true,"api":"strata","freeGraphicsMemoryMiB":""" +
                needed + "}]}")
        }).Build();

    [Fact]
    public void The_setting_reaches_the_machine_the_guard_is_given()
    {
        using var folder = new ScratchFolder("card-memory-config-");
        IConfiguration configuration = ConfigFile(folder, 12000);

        Assert.Equal(12000, Assert.Single(FleetOptions.Load(configuration, new FleetConfigStore(configuration)).Nodes).FreeGraphicsMemoryMiB);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    [InlineData(1_048_577)]
    public void A_figure_that_makes_no_sense_is_refused(int needed)
    {
        using var folder = new ScratchFolder("card-memory-config-");

        Exception refused = Assert.ThrowsAny<Exception>(() => new FleetConfigStore(ConfigFile(folder, needed)));

        Assert.Contains("freeGraphicsMemoryMiB", refused.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_save_from_the_web_ui_keeps_it()
    {
        var saved = new FleetNodeConfig("hub", "http://127.0.0.1:8080/v1", "m", "local", FreeGraphicsMemoryMiB: 12000);

        Assert.Equal(12000, FleetConfigStore.MergeNode(new FleetConfigNodeUpdate("hub", "http://127.0.0.1:8080/v1", "m", "local"), saved).FreeGraphicsMemoryMiB);
    }
}
