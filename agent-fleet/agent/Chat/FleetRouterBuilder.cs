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
        nodeClients.CardGuard?.UseMachines(nodes);
        FleetNodeDefinition fallbackNode = nodes.Single(node => node.Fallback);

        Dictionary<string, IChatClient> models = nodes.ToDictionary(node => node.Name, BuildModelClient, StringComparer.Ordinal);
        IChatClient fallbackClient = BuildNodeClient(fallbackNode, models[fallbackNode.Name], fallback: null);
        IChatClient triageClient = BuildTriageClient(config, fallbackNode);
        List<FleetRouteTarget> routeTargets = [.. nodes
            .Select(node => new FleetRouteTarget(
                node,
                node.Fallback
                    ? fallbackClient
                    : BuildNodeClient(node, models[node.Name], node.Vision ? null : new FleetFallback(fallbackClient, fallbackNode))))];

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
            contextJournal, testFirst: testFirstMode, standIn: BuildStandIn(nodes, models));
    }

    // The light machines that pick a chat's machine while the routing model gives no answer. Each is asked through the same model client
    // as its answers: that client keeps one context size for a while, and at another size Ollama would load the model again for the
    // question and once more for the answer. No fallback: a pick by the fallback machine says no more than sending the chat there.
    private TriageStandIn BuildStandIn(IReadOnlyList<FleetNodeDefinition> nodes, Dictionary<string, IChatClient> models) =>
        new([.. nodes.Where(TriageStandIn.CanBe).Select(node => new FleetRouteTarget(node, new ResilientChatClient(models[node.Name], ContextOf(node))))],
            dependencies.HealthMonitor);

    // One machine's client: its model, wrapped so that a failed attempt falls back.
    private IChatClient BuildNodeClient(FleetNodeDefinition node, IChatClient model, FleetFallback? fallback) =>
        new ResilientChatClient(model, ContextOf(node), fallback, contextJournal);

    // One machine's model behind the fleet's telemetry.
    private IChatClient BuildModelClient(FleetNodeDefinition node) =>
        FleetTelemetry.Instrument(OllamaNodeClient.Create(
            new OllamaNodeConnection(
                node.OpenAiEndpoint,
                node.Model,
                node.Api,
                node.ContextLength ?? nodeClients.DefaultContextLength,
                fleetOptions.NetworkTimeout,
                node.Thinking,
                Fitter: nodeClients.ContextFitter,
                NodeName: node.Name,
                CardGuard: nodeClients.CardGuard,
                ContextIsSet: node.ContextLength is not null),
            nodeClients.LoggerFactory.CreateLogger($"AgentFleet.Node.{node.Name}")), nodeClients.LoggerFactory);

    private FleetNodeContext ContextOf(FleetNodeDefinition node) =>
        new(node, dependencies.HealthMonitor, nodeClients.LoggerFactory.CreateLogger($"AgentFleet.Node.{node.Name}"));

    // The triage classifier runs on the fallback node's machine, with its own small model. On a Magnitude, Junie Local or Strata
    // machine it goes to the Ollama beside it: each holds one model at a time, so a triage question would unload the working model (tens of
    // seconds to load it back), and the small models triage uses are not ones they run. That Ollama must not take the graphics card
    // the engine needs to itself, so the question is asked on the processor alone (see TriageConnection).
    private IChatClient BuildTriageClient(FleetConfig config, FleetNodeDefinition fallbackNode) =>
        TriageClient(TriageConnection(config, fallbackNode, fleetOptions.NetworkTimeout, nodeClients.CardGuard), fallbackNode, dependencies.HealthMonitor,
            nodeClients.LoggerFactory);

    /// <summary>
    /// The triage classifier's client on the fallback machine. Its answers tell the health monitor about the machine only when the
    /// question goes to the machine's own server: on a hub that holds one model it goes to the Ollama beside it, and an answer from
    /// there (or an empty one) is not news about the engine the hub's model runs on.
    /// </summary>
    /// <param name="connection">Where the question is asked (see TriageConnection).</param>
    /// <param name="fallbackNode">The fallback machine.</param>
    /// <param name="health">The health monitor that tracks the machines.</param>
    /// <param name="loggers">Makes the client's log.</param>
    internal static IChatClient TriageClient(OllamaNodeConnection connection, FleetNodeDefinition fallbackNode, FleetHealthMonitor health, ILoggerFactory loggers) =>
        new ResilientChatClient(
            FleetTelemetry.Instrument(OllamaNodeClient.Create(connection, loggers.CreateLogger("AgentFleet.Triage")), loggers),
            new FleetNodeContext(fallbackNode, health, loggers.CreateLogger("AgentFleet.Triage")),
            reportsHealth: !fallbackNode.HoldsOneModel);

    /// <summary>
    /// Where the triage classifier is asked: the fallback machine's own server, or the Ollama beside a Magnitude, Junie Local or Strata server.
    /// Beside such an engine the question is asked on the processor alone (no graphics layers), and the card guard, when given, checks
    /// after each answer that the routing model stayed off the card: the engine needs the card to itself.
    /// </summary>
    /// <param name="config">The saved configuration, which names the routing model.</param>
    /// <param name="fallbackNode">The fallback machine.</param>
    /// <param name="networkTimeout">How long a question may take.</param>
    /// <param name="cardGuard">The guard that checks the card, also for a fallback Ollama with a Strata server on its computer; none: no check.</param>
    internal static OllamaNodeConnection TriageConnection(FleetConfig config, FleetNodeDefinition fallbackNode, TimeSpan networkTimeout,
        GraphicsCardGuard? cardGuard = null) =>
        fallbackNode.HoldsOneModel
            ? new OllamaNodeConnection(NodeApi.OllamaBeside(fallbackNode.OpenAiEndpoint), config.TriageModel, null, OllamaNodeClient.TriageContextLength,
                networkTimeout, NodeName: fallbackNode.Name, CardGuard: cardGuard, ProcessorOnly: true)
            : new OllamaNodeConnection(fallbackNode.OpenAiEndpoint, config.TriageModel, fallbackNode.Api, OllamaNodeClient.TriageContextLength,
                networkTimeout, NodeName: fallbackNode.Name, CardGuard: cardGuard);
}
