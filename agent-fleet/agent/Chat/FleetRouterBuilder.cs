using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Builds the model router for one saved configuration: a client for each machine, the triage
/// client on the fallback machine, and the route table the router chooses from.
/// </summary>
internal sealed class FleetRouterBuilder(
    FleetOptions fleetOptions,
    FleetRouterDependencies dependencies,
    FleetContextJournal contextJournal,
    FleetNodeClientDefaults nodeClients,
    TestFirstMode testFirstMode)
{
    /// <summary>
    /// Builds the routing client for a saved configuration. The nodes the configuration names replace the current ones, and the
    /// health monitor's cached results are dropped first so the new machines are probed afresh.
    /// </summary>
    public FleetRoutingChatClient Build(FleetConfig config)
    {
        IReadOnlyList<FleetNodeDefinition> nodes = fleetOptions.ReplaceNodes(config);
        dependencies.HealthMonitor.Forget();
        FleetNodeDefinition fallbackNode = nodes.Single(node => node.Fallback);

        IChatClient fallbackClient = BuildNodeClient(fallbackNode, fallback: null);
        IChatClient triageClient = BuildTriageClient(config, fallbackNode);
        List<FleetRouteTarget> routeTargets = nodes
            .Select(node => new FleetRouteTarget(
                node,
                node.Fallback
                    ? fallbackClient
                    : BuildNodeClient(node, node.Vision ? null : new FleetFallback(fallbackClient, fallbackNode))))
            .ToList();

        return new FleetRoutingChatClient(
            triageClient,
            routeTargets,
            new FleetRouterServices(
                dependencies.HealthMonitor,
                dependencies.ModeService,
                dependencies.PlanModeService,
                dependencies.PlanStore,
                dependencies.ReadOnlyTools,
                dependencies.ActivityLog,
                nodeClients.LoggerFactory.CreateLogger("AgentFleet.Router")),
            contextJournal, testFirst: testFirstMode);
    }

    // One machine's client: its model behind the fleet's telemetry, wrapped so that a failed attempt falls back.
    private IChatClient BuildNodeClient(FleetNodeDefinition node, FleetFallback? fallback) =>
        new ResilientChatClient(
            FleetTelemetry.Instrument(OllamaNodeClient.Create(
                new OllamaNodeConnection(
                    node.OpenAiEndpoint,
                    node.Model,
                    node.Api,
                    node.ContextLength ?? nodeClients.DefaultContextLength,
                    fleetOptions.NetworkTimeout,
                    node.Thinking,
                    Fitter: nodeClients.ContextFitter,
                    NodeName: node.Name),
                nodeClients.LoggerFactory.CreateLogger($"AgentFleet.Node.{node.Name}")), nodeClients.LoggerFactory),
            new FleetNodeContext(node, dependencies.HealthMonitor, nodeClients.LoggerFactory.CreateLogger($"AgentFleet.Node.{node.Name}")),
            fallback,
            contextJournal);

    // The triage classifier runs on the fallback node's machine, with its own small model.
    private IChatClient BuildTriageClient(FleetConfig config, FleetNodeDefinition fallbackNode) =>
        new ResilientChatClient(
            FleetTelemetry.Instrument(OllamaNodeClient.Create(new OllamaNodeConnection(fallbackNode.OpenAiEndpoint, config.TriageModel, fallbackNode.Api, OllamaNodeClient.TriageContextLength,
                fleetOptions.NetworkTimeout, NodeName: fallbackNode.Name), nodeClients.LoggerFactory.CreateLogger("AgentFleet.Triage")), nodeClients.LoggerFactory),
            new FleetNodeContext(fallbackNode, dependencies.HealthMonitor, nodeClients.LoggerFactory.CreateLogger("AgentFleet.Triage")));
}
