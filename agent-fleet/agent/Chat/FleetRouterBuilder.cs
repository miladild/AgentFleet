using Microsoft.Extensions.AI;

namespace AgentFleet;

// Builds the model router for one saved configuration: a client for each machine, the triage
// client on the fallback machine, and the route table the router chooses from.
internal sealed class FleetRouterBuilder(
    FleetOptions fleetOptions,
    FleetHealthMonitor healthMonitor,
    FleetModeService modeService,
    FleetPlanModeService planModeService,
    FleetPlanStore planStore,
    SwappableNameSet readOnlyTools,
    FleetActivityLog activityLog,
    FleetContextJournal contextJournal,
    IContextWindowFitter contextFitter,
    int defaultContextLength,
    ILoggerFactory loggerFactory,
    TestFirstMode testFirstMode)
{
    public FleetRoutingChatClient Build(FleetConfig config)
    {
        IReadOnlyList<FleetNodeDefinition> nodes = fleetOptions.ReplaceNodes(config);
        healthMonitor.Forget();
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
                healthMonitor,
                modeService,
                planModeService,
                planStore,
                readOnlyTools,
                activityLog,
                loggerFactory.CreateLogger("AgentFleet.Router")),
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
                    node.ContextLength ?? defaultContextLength,
                    fleetOptions.NetworkTimeout,
                    node.Thinking,
                    Fitter: contextFitter,
                    NodeName: node.Name),
                loggerFactory.CreateLogger($"AgentFleet.Node.{node.Name}")), loggerFactory),
            node,
            healthMonitor,
            loggerFactory.CreateLogger($"AgentFleet.Node.{node.Name}"),
            fallback,
            contextJournal);

    // The triage classifier runs on the fallback node's machine, with its own small model.
    private IChatClient BuildTriageClient(FleetConfig config, FleetNodeDefinition fallbackNode) =>
        new ResilientChatClient(
            FleetTelemetry.Instrument(OllamaNodeClient.Create(new OllamaNodeConnection(fallbackNode.OpenAiEndpoint, config.TriageModel, fallbackNode.Api, OllamaNodeClient.TriageContextLength,
                fleetOptions.NetworkTimeout, NodeName: fallbackNode.Name), loggerFactory.CreateLogger("AgentFleet.Triage")), loggerFactory),
            fallbackNode,
            healthMonitor,
            loggerFactory.CreateLogger("AgentFleet.Triage"));
}
