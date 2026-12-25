using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// Builds the routing client that the router tests drive: a config file in the scratch folder, one route target per node,
/// and the health, mode and plan services over that config.
/// </summary>
internal static class RouterRig
{
    /// <summary>
    /// Builds a router over the given nodes. Node i is the i-th machine in the config. When there is more than one node, the
    /// second one is saved as a standard-tier machine named "worker". The first node is also the triage client; a router with
    /// one node never triages, so only multi-node routers ever ask it anything.
    /// </summary>
    /// <param name="root">The scratch folder that holds the config and the plans.</param>
    /// <param name="configFileName">The config file name inside the scratch folder.</param>
    /// <param name="nodes">The fake machines, hub first.</param>
    /// <param name="mode">The fleet mode to set before the options load, or null to leave the mode as it is.</param>
    /// <param name="journal">The context journal the router records into.</param>
    /// <param name="probe">Builds the handler that answers the health probes. Defaults to a healthy machine that lists "test-model:latest".</param>
    /// <param name="workerTier">The tier of the second machine.</param>
    /// <param name="logger">Where the router logs. Nowhere by default.</param>
    /// <returns>The router and the options it was built from.</returns>
    public static (FleetRoutingChatClient Router, FleetOptions Options) Build(
        string root,
        string configFileName,
        IChatClient[] nodes,
        FleetMode? mode,
        FleetContextJournal journal,
        Func<HttpMessageHandler>? probe = null,
        string workerTier = FleetTiers.Standard,
        ILogger? logger = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONFIG_PATH"] = Path.Combine(root, configFileName),
                ["FLEET_PLANS_DIR"] = Path.Combine(root, "plans"),
                ["HUB_OLLAMA_MODEL"] = "test-model"
            })
            .Build();
        var configStore = new FleetConfigStore(configuration);
        if (nodes.Length > 1)
        {
            var workerConfig = new FleetNodeConfig("worker", "http://127.0.0.1:11434/v1", "test-model", "worker", workerTier);
            configStore.Save(configStore.Current with { Nodes = [configStore.Current.Nodes[0], workerConfig] });
        }

        var modeService = new FleetModeService(configStore);
        if (mode is { } chosen)
        {
            modeService.SetMode(chosen);
        }

        FleetOptions options = FleetOptions.Load(configuration, configStore);
        List<FleetRouteTarget> targets = options.Nodes.Select((node, i) => new FleetRouteTarget(node, nodes[i])).ToList();
        Func<HttpMessageHandler> answer = probe ?? (() => new HealthyNodeHandler("test-model:latest"));
        var router = new FleetRoutingChatClient(
            nodes[0],
            targets,
            new FleetRouterServices(
                new FleetHealthMonitor(options, new TestHttpClientFactory(answer, infiniteTimeout: false)),
                modeService,
                new FleetPlanModeService(configStore),
                new FleetPlanStore(configuration),
                new HashSet<string>(),
                new FleetActivityLog(),
                logger ?? NullLogger.Instance),
            journal);
        return (router, options);
    }
}
