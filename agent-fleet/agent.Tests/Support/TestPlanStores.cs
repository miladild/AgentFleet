using Microsoft.Extensions.Configuration;

namespace AgentFleet.Tests;

// Plan stores for the tests: each keeps its plans in the folder the test gives it.
internal static class TestPlanStores
{
    public static FleetPlanStore Open(string plansDir) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_PLANS_DIR"] = plansDir })
        .Build());
}
