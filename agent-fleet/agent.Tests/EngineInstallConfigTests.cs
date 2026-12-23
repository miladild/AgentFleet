using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

public sealed class EngineInstallConfigTests
{
    private static readonly FleetNodeConfig Allowed = EngineInstallFixture.Node();

    private static FleetConfigNodeUpdate Update(string url) => new("worker", url, "m", "worker", "standard", false, false);

    [Fact]
    public void The_block_is_read_from_the_file_and_kept_by_a_save()
    {
        using var folder = new ScratchFolder("engine-config-");
        string path = folder.WriteFile("fleet.config.json",
            """
            {"triageModel":"t","mode":"conservative","planModeEnabled":false,"tools":{},"nodes":[
            {"name":"hub","url":"http://127.0.0.1:11434/v1","model":"m","purpose":"local","tier":"heavy","fallback":true},
            {"name":"worker","url":"http://192.0.2.10:11434/v1","model":"m","purpose":"worker","tier":"standard","engineInstall":{"enabled":true}}]}
            """);
        FleetConfigStore Open() => new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = path }).Build());

        FleetConfigStore store = Open();
        store.Save(store.Current);

        FleetConfig reopened = Open().Current;
        Assert.Null(reopened.Nodes.Single(node => node.Name == "hub").EngineInstall);
        Assert.True(reopened.Nodes.Single(node => node.Name == "worker").EngineInstall!.Enabled);
    }

    [Fact]
    public void A_save_from_the_web_ui_keeps_the_permission_and_cannot_give_it()
    {
        Assert.True(FleetConfigStore.MergeNode(Update("http://192.0.2.10:11434/v1"), Allowed).EngineInstall!.Enabled);
        Assert.Null(FleetConfigStore.MergeNode(Update("http://192.0.2.10:11434/v1"), Allowed with { EngineInstall = null }).EngineInstall);
        Assert.Null(FleetConfigStore.MergeNode(Update("http://192.0.2.10:11434/v1"), null).EngineInstall);
    }

    [Fact]
    public void The_permission_does_not_move_to_another_computer()
    {
        FleetWorkerWorkspaceConfig elsewhere = Allowed.Workspace! with { Host = "192.0.2.11" };

        Assert.Null(FleetConfigStore.MergeNode(Update("http://127.0.0.1:11434/v1"), Allowed).EngineInstall);
        Assert.Null(FleetConfigStore.MergeNode(Update("http://192.0.2.10:9000/v1") with { Workspace = elsewhere }, Allowed).EngineInstall);
        Assert.Null(FleetConfigStore.MergeNode(Update("http://192.0.2.10:9000/v1") with { ClearWorkspace = true }, Allowed).EngineInstall);
    }
}
