namespace AgentFleet.Tests;

public sealed partial class VisionModeTests
{
    // ---- The overall status ----

    private static NodeHealthSnapshot Ready(string name) => new(name, "m", true, true, true, DateTimeOffset.UtcNow, null);

    private static NodeHealthSnapshot TurnedOff(string name) =>
        new(name, "m", false, false, false, DateTimeOffset.UtcNow, NodeHealthSnapshot.TurnedOffFailure);

    private static NodeHealthSnapshot NotReady(string name) =>
        new(name, "m", false, false, false, DateTimeOffset.UtcNow, "unreachable");

    [Fact]
    public void The_status_stays_ok_with_a_turned_off_vision_machine_and_every_other_machine_ready()
    {
        Assert.Equal("ok", FleetHealthRollup.Status([Ready("hub"), Ready("worker"), TurnedOff("vision")], "hub"));
    }

    [Fact]
    public void The_status_is_degraded_when_a_real_machine_is_not_ready()
    {
        Assert.Equal("degraded", FleetHealthRollup.Status([Ready("hub"), NotReady("worker"), TurnedOff("vision")], "hub"));
        Assert.Equal("degraded", FleetHealthRollup.Status([Ready("hub"), NotReady("vision")], "hub"));
    }

    [Fact]
    public void The_status_is_unhealthy_when_the_fallback_is_not_ready_as_before()
    {
        Assert.Equal("unhealthy", FleetHealthRollup.Status([NotReady("hub"), Ready("worker"), TurnedOff("vision")], "hub"));
        Assert.Equal("unhealthy", FleetHealthRollup.Status([NotReady("hub"), Ready("worker")], "hub"));
    }

    // ---- Setup report ----

    [Fact]
    public void A_turned_off_vision_machine_is_not_a_setup_failure()
    {
        FleetConfigStore store = ConfigStore();
        store.Save(WithNodes(store, Hub(), Worker(), Vision("off")));
        FleetNodeDefinition vision = Options(store).GetNode("vision");

        SetupCheck check = FleetSetupService.NodeCheck(vision, TurnedOff("vision"), false, FleetSetupService.Hub(Array.Empty<string>()));

        Assert.Equal(FleetSetupService.Info, check.Status);
        Assert.Contains("turned off", check.Title);
    }
}
