using System.Text.Json;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>One configured node with the client that sends requests to it.</summary>
internal sealed record FleetRouteTarget(FleetNodeDefinition Node, IChatClient Client);

/// <summary>The services a router works with. They travel together so the router's constructor takes a short list.</summary>
internal sealed record FleetRouterServices(
    FleetHealthMonitor HealthMonitor,
    FleetModeService ModeService,
    FleetPlanModeService PlanModeService,
    FleetPlanStore PlanStore,
    IReadOnlySet<string> ReadOnlyTools,
    FleetActivityLog ActivityLog,
    ILogger Logger);

/// <summary>
/// Sends each request to one of the configured nodes. Which nodes exist, what tier each
/// serves, which one handles images and which one is the fallback all come from
/// fleet.config.json - nothing here knows a machine's name.
/// </summary>
internal sealed partial class FleetRoutingChatClient : IChatClient
{
    /// <summary>What a router is built from. A change in any machine, its vision mode included, or in the triage model needs a new router.</summary>
    internal static string Fingerprint(FleetConfig config) => JsonSerializer.Serialize(new { config.Nodes, config.TriageModel });

    /// <summary>
    /// Set by the plan runner to preserve the step's requested tier. Conservative mode routes by tier;
    /// Aggressive mode prefers the hub unless the step has an explicit machine choice.
    /// </summary>
    public const string RunnerTierKey = "fleet.runner.tier";

    /// <summary>Set on a plan runner request whose step names one machine. The call goes to that machine, and is refused when it is not a configured text machine.</summary>
    public const string RunnerMachineKey = "fleet.runner.machine";

    /// <summary>Set on a plan runner request that is not carrying out a step (see IStepAgent.OpenSession(role)).</summary>
    public const string RunnerRoleKey = "fleet.runner.role";

    /// <summary>Set on a plan runner request whose step may dispute a frozen test (the dispute_test tool is offered only then).</summary>
    public const string RunnerDisputeKey = "fleet.runner.dispute";

    /// <summary>Set on a plan runner request whose step may look things up on the web. The web tools are offered only then.</summary>
    public const string RunnerWebKey = "fleet.runner.web";

    private readonly IChatClient _triageClient;
    private readonly IReadOnlyList<FleetRouteTarget> _targets;
    private readonly IReadOnlyList<FleetRouteTarget> _textTargets;
    private readonly IReadOnlyList<FleetRouteTarget> _visionTargets;
    private readonly bool _visionTurnedOff;
    private readonly IReadOnlyDictionary<string, FleetRouteTarget> _byName;
    private readonly FleetRouteTarget _fallback;
    private readonly FleetHealthMonitor _healthMonitor;
    private readonly FleetModeService _modeService;
    private readonly FleetPlanModeService _planModeService;
    private readonly FleetPlanStore _planStore;
    private readonly IReadOnlySet<string> _readOnlyTools;
    private readonly FleetActivityLog _activityLog;
    private readonly ILogger _logger;
    private readonly FleetContextJournal? _journal;
    private bool _disposed;
    private readonly TestFirstMode _testFirst;

    /// <summary>
    /// Creates the router over the triage client and the route targets. At least one text node is required. The text node marked
    /// as the fallback serves plan monitoring, continued tool rounds and any request no other node takes.
    /// </summary>
    public FleetRoutingChatClient(
        IChatClient triageClient,
        IReadOnlyList<FleetRouteTarget> targets,
        FleetRouterServices services,
        FleetContextJournal? journal = null,
        TestFirstMode testFirst = TestFirstMode.Off)
    {
        _testFirst = testFirst;
        _journal = journal;
        _triageClient = triageClient;
        _targets = targets;
        _healthMonitor = services.HealthMonitor;
        _modeService = services.ModeService;
        _planModeService = services.PlanModeService;
        _planStore = services.PlanStore;
        _readOnlyTools = services.ReadOnlyTools;
        _activityLog = services.ActivityLog;
        _logger = services.Logger;

        _textTargets = [.. targets.Where(target => !target.Node.Vision)];
        // A vision machine the owner turned off is never routed to; images then get the note that says how to turn it on.
        _visionTargets = [.. targets.Where(target => target.Node.Vision && !target.Node.IsTurnedOff)];
        _visionTurnedOff = targets.Any(target => target.Node.IsTurnedOff);
        _byName = targets.ToDictionary(target => target.Node.Name, StringComparer.Ordinal);

        if (_textTargets.Count == 0)
        {
            throw new ArgumentException("At least one text node is required.", nameof(targets));
        }

        _fallback = _textTargets.Single(target => target.Node.Fallback);
    }

    /// <summary>
    /// Answers a request in one piece: picks the node, applies plan mode and returns the node's response with the plan-mode guard
    /// on its calls. Unlike the streamed answer, this response carries no "via" footer.
    /// </summary>
    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> messageList = PrepareMessages(messages);
        string? runnerTier = RunnerCallContext.Tier(options);
        string? runnerMachine = RunnerCallContext.Machine(options);
        PlanGateResult gate = PlanGateFor(messageList, runnerTier);
        // Non-streaming path isn't used by the AG-UI chat flow today, so it doesn't get
        // the "answered by" footer that GetStreamingResponseAsync appends.
        (FleetRouteTarget target, string routeReason) = await SelectTargetWithJournalAsync(messageList, gate, runnerTier, runnerMachine, cancellationToken);
        RoutedStream routed = RouteRequest(new RoutingRequest(messageList, runnerTier, runnerMachine, gate), target, routeReason, options);
        ChatResponse response;
        try
        {
            using (RunnerCallContext.EnterTelemetry(routed.Carried))
            {
                response = await target.Client.GetResponseAsync(routed.SendMessages, FleetVisionImages.StripToolsIfVision(target, routed.SendOptions), cancellationToken);
            }
            RecordTiming(routed.StepRound, OllamaTimings.From(response.RawRepresentation));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _journal?.RecordError(_journal?.ActualNode ?? target.Node.Name, "response", exception.Message);
            throw;
        }

        string servedBy = _journal?.ActualNode ?? target.Node.Name;
        _journal?.RecordAssistantOutput(servedBy, response.Text ?? string.Empty,
            response.Messages.Sum(message => message.Contents.Count(content => content is FunctionCallContent)));
        GuardResponseCalls(response, gate);
        return response;
    }

    /// <summary>Returns this router for its own type and passes every other service lookup to the triage client.</summary>
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceType == typeof(FleetRoutingChatClient)
            ? this
            : _triageClient.GetService(serviceType, serviceKey);
    }

    /// <summary>Disposes the triage client and every node client. Calling it again does nothing.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _triageClient.Dispose();
        foreach (FleetRouteTarget target in _targets)
        {
            target.Client.Dispose();
        }
    }

    // Plan mode guards the calls of the answer, as it guards each update of a stream.
    private void GuardResponseCalls(ChatResponse response, PlanGateResult gate)
    {
        foreach (ChatMessage message in response.Messages)
        {
            var asUpdate = new ChatResponseUpdate(message.Role, message.Contents);
            message.Contents = PlanGate.GuardCalls(asUpdate, gate, _readOnlyTools).Contents;
        }
    }

    // A request's plan gate. A plan runner's call is not planning, so the gate is off for it.
    private PlanGateResult PlanGateFor(IReadOnlyList<ChatMessage> messageList, string? runnerTier) =>
        runnerTier is null
            ? PlanGate.Evaluate(_planModeService.Effective, messageList, _planStore)
            : new PlanGateResult(PlanPhase.Off, null);

    // Runs once the target is chosen: reads the runner values, applies plan mode, records the route and injects the context.
    private RoutedStream RouteRequest(RoutingRequest request, FleetRouteTarget target, string routeReason, ChatOptions? options)
    {
        StepToolActivity? stepRound = RunnerCallContext.Activity(options);
        string? runnerRole = RunnerCallContext.Role(options);
        RunnerCallContext.Telemetry? carried = RunnerCallContext.TelemetryOf(options);
        ChatOptions? strippedOptions = RunnerCallContext.Strip(options);

        var planModeEnvironment = new PlanModeEnvironment(_readOnlyTools, _testFirst, _textTargets);
        (IReadOnlyList<ChatMessage> sendMessages, ChatOptions? sendOptions) = FleetPlanModeInjection.ApplyPlanMode(request.Messages, strippedOptions, request.Gate, planModeEnvironment);
        sendOptions = ForRole(runnerRole, sendOptions, RunnerCallContext.IsRunnerCall(options));
        RecordRoute(target, request.Gate, request.Tier, routeReason);
        ContextInjectionParts context = ContextBlock(target.Node);
        // The stable part leads the prompt and stays the same between calls; what changes per call goes after the conversation.
        sendMessages = StartAnswer(runnerRole, ContextInjection.ApplyTail(ContextInjection.Apply(sendMessages, context.Stable), context.Tail));
        carried = carried is null || stepRound is null ? carried : carried with { Round = stepRound, Injection = context.Stable };
        return new RoutedStream(target.Node.Name, stepRound, carried, sendMessages, sendOptions);
    }

    // What a request carries into routing: its messages, the runner's tier and machine, and the plan gate.
    private sealed record RoutingRequest(IReadOnlyList<ChatMessage> Messages, string? Tier, string? Machine, PlanGateResult Gate);

    private sealed record RoutedStream(
        string Route,
        StepToolActivity? StepRound,
        RunnerCallContext.Telemetry? Carried,
        IReadOnlyList<ChatMessage> SendMessages,
        ChatOptions? SendOptions);

    // The context a request to this node carries as system messages: the stable block (style, decisions, handoff) for the
    // front and the volatile tail (artifact checks, recent checks and errors) for the end.
    private ContextInjectionParts ContextBlock(FleetNodeDefinition node)
    {
        string? style = AgentStylePrompt.Build(node);
        return _journal is null ? new ContextInjectionParts(style, null) : _journal.BuildInjectionParts(node.Name, style);
    }

    private static void RecordTiming(StepToolActivity? stepRound, OllamaCallTiming? timing)
    {
        if (stepRound is not null && timing is { } reported)
        {
            stepRound.RecordModelCall(reported);
        }
    }

    private IReadOnlyList<ChatMessage> PrepareMessages(IEnumerable<ChatMessage> messages)
    {
        IReadOnlyList<ChatMessage> messageList = FleetVisionImages.ReconstructImages(Materialize(messages));
        if (_visionTargets.Count > 0)
        {
            return messageList;
        }

        return FleetVisionImages.StripImages(messageList, _visionTurnedOff ? TurnedOffImageNote : NoVisionImageNote);
    }

    // With no vision node configured, a text model would either error on the image or
    // silently ignore it and answer as if it had seen it. Replace it with a plain note
    // so the model can say it could not see the attachment.
    private const string NoVisionImageNote = "[An image was attached, but this fleet has no vision node configured, so it could not be read.]";

    // Said when the vision machine exists but is turned off: it is not contacted, and the owner can switch it on from Machines or the script.
    private const string TurnedOffImageNote =
        "[An image was attached, but the vision machine is turned off, so it could not be read. To use it, set its visionMode to ondemand under Machines, or run Set-FleetVision.ps1.]";

    // A rewrite's answer is started for it (see FileRewrite.AnswerStart).
    /// <summary>Adds the rewrite's answer opening to a file-rewrite request so the model continues from it. Other roles are returned unchanged.</summary>
    internal static IReadOnlyList<ChatMessage> StartAnswer(string? role, IReadOnlyList<ChatMessage> messages) =>
        role == PlanRunnerToolPolicy.FileRewriteRole
            ? [.. messages, new ChatMessage(ChatRole.Assistant, FileRewrite.AnswerStart)]
            : messages;

    // A rewrite is told only how to answer: the agent's own instructions describe tools it is not offered.
    /// <summary>
    /// Gives a file-rewrite request the rewrite's own instructions in place of the agent's, because the agent's describe tools the
    /// rewrite is not offered. Other roles keep their options.
    /// </summary>
    internal static ChatOptions? ForRole(string? role, ChatOptions? options, bool fromRunner = false)
    {
        if (fromRunner && role is null or PlanRunnerToolPolicy.TestWriterRole)
        {
            return ForStepWorker(options);
        }

        if (role != PlanRunnerToolPolicy.FileRewriteRole)
        {
            return options;
        }

        ChatOptions rewrite = options?.Clone() ?? new ChatOptions();
        rewrite.Instructions = FileRewrite.Instructions;
        return rewrite;
    }

    /// <summary>
    /// Gives a request from a model carrying out a step its own short instructions in place of the chat agent's text, which
    /// describes tools the step worker is not offered. Only the leading chat text is replaced: what was appended after it (the
    /// machine path paragraph) stays. Options whose instructions do not start with the chat text are returned unchanged.
    /// </summary>
    private static ChatOptions? ForStepWorker(ChatOptions? options)
    {
        string chatText = AgentInstructions.Build();
        if (options?.Instructions is not { } current || !current.StartsWith(chatText, StringComparison.Ordinal))
        {
            return options;
        }

        ChatOptions worker = options.Clone();
        worker.Instructions = StepWorkerInstructions.Build((options.Tools ?? []).Select(tool => tool.Name)) + current[chatText.Length..];
        return worker;
    }

    private static IReadOnlyList<ChatMessage> Materialize(IEnumerable<ChatMessage> messages) =>
        messages as IReadOnlyList<ChatMessage> ?? [.. messages];
}
