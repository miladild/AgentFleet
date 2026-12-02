namespace AgentFleet.Tests;

public sealed partial class VisionModeTests
{
    // ---- What a health check asks ----

    [Fact]
    public async Task An_off_machine_gets_no_request_of_any_kind_not_even_when_forced()
    {
        var (monitor, _, machine) = Health(Config(Hub(), Worker(), Vision("off")));

        NodeHealthSnapshot routine = await monitor.GetNodeAsync("vision", forceProbe: true);
        NodeHealthSnapshot forced = await monitor.GetNodeAsync("vision", forceProbe: true, forceInferenceProbe: true);

        Assert.Empty(machine.Paths);
        foreach (NodeHealthSnapshot snapshot in new[] { routine, forced })
        {
            Assert.True(snapshot.TurnedOff);
            Assert.False(snapshot.Ready);
            Assert.False(snapshot.Reachable);
            Assert.Equal("turned_off", snapshot.Failure);
        }
    }

    [Fact]
    public async Task An_ondemand_machine_is_asked_only_for_its_model_list()
    {
        var (monitor, _, machine) = Health(Config(Hub(), Worker(), Vision("ondemand")));

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("vision", forceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Null(snapshot.Failure);
        Assert.Equal(new[] { "/api/tags" }, machine.Paths);
    }

    [Fact]
    public async Task An_ondemand_machine_is_asked_for_inference_when_a_forced_probe_asks_for_it()
    {
        var (monitor, _, machine) = Health(Config(Hub(), Worker(), Vision("ondemand")));

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("vision", forceProbe: true, forceInferenceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Contains("/api/chat", machine.Paths);
    }

    [Fact]
    public async Task An_always_machine_is_checked_as_before()
    {
        var (monitor, _, machine) = Health(Config(Hub(), Worker(), Vision("always")), psJson: "{\"models\":[]}");

        Assert.True((await monitor.GetNodeAsync("vision", forceProbe: true)).Ready);

        Assert.Equal(new[] { "/api/tags", "/api/ps", "/api/chat" }, machine.Paths);
    }

    [Fact]
    public async Task A_text_machine_is_still_asked_for_inference_whatever_the_vision_setting()
    {
        var (monitor, _, machine) = Health(Config(Hub(), Worker(), Vision("ondemand")));

        Assert.True((await monitor.GetNodeAsync("worker", forceProbe: true)).Ready);

        Assert.Contains("/api/chat", machine.Paths);
    }

    [Fact]
    public async Task Switching_the_mode_is_seen_at_the_next_check_in_both_directions()
    {
        FleetConfigStore store = ConfigStore();
        store.Save(WithNodes(store, Hub(), Worker(), Vision("ondemand")));
        FleetOptions options = Options(store);
        var machine = new Machine("{\"models\":[]}");
        var monitor = new FleetHealthMonitor(options, TestHttpClientFactory.Shared(machine));
        Assert.True((await monitor.GetNodeAsync("vision", forceProbe: true)).Ready);

        // What a save does: the machines are replaced and the health snapshots are dropped.
        store.Save(WithNodes(store, Hub(), Worker(), Vision("off")));
        options.ReplaceNodes(store.Current);
        monitor.Forget();
        int before = machine.Paths.Count;
        Assert.True((await monitor.GetNodeAsync("vision")).TurnedOff);
        Assert.Equal(before, machine.Paths.Count);

        store.Save(WithNodes(store, Hub(), Worker(), Vision("ondemand")));
        options.ReplaceNodes(store.Current);
        monitor.Forget();
        NodeHealthSnapshot back = await monitor.GetNodeAsync("vision");

        Assert.True(back.Ready);
        Assert.Contains(machine.Paths.Skip(before), path => path == "/api/tags");
    }
}
