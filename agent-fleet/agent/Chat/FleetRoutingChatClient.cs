using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace AgentFleet;

internal sealed record FleetRouteTarget(FleetNodeDefinition Node, IChatClient Client);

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
    public const string RunnerMachineKey = "fleet.runner.machine";

    /// <summary>Set on a plan runner request that is not carrying out a step (see IStepAgent.OpenSession(role)).</summary>
    public const string RunnerRoleKey = "fleet.runner.role";

    /// <summary>Set on a plan runner request whose step may dispute a frozen test (the dispute_test tool is offered only then).</summary>
    public const string RunnerDisputeKey = "fleet.runner.dispute";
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

    public FleetRoutingChatClient(
        IChatClient triageClient,
        IReadOnlyList<FleetRouteTarget> targets,
        FleetHealthMonitor healthMonitor,
        FleetModeService modeService,
        FleetPlanModeService planModeService,
        FleetPlanStore planStore,
        IReadOnlySet<string> readOnlyTools,
        FleetActivityLog activityLog,
        ILogger logger,
        FleetContextJournal? journal = null,
        TestFirstMode testFirst = TestFirstMode.Off)
    {
        _testFirst = testFirst;
        _journal = journal;
        _triageClient = triageClient;
        _targets = targets;
        _healthMonitor = healthMonitor;
        _modeService = modeService;
        _planModeService = planModeService;
        _planStore = planStore;
        _readOnlyTools = readOnlyTools;
        _activityLog = activityLog;
        _logger = logger;

        _textTargets = targets.Where(target => !target.Node.Vision).ToList();
        // A vision machine the owner turned off is never routed to; images then get the note that says how to turn it on.
        _visionTargets = targets.Where(target => target.Node.Vision && !target.Node.IsTurnedOff).ToList();
        _visionTurnedOff = targets.Any(target => target.Node.IsTurnedOff);
        _byName = targets.ToDictionary(target => target.Node.Name, StringComparer.Ordinal);

        if (_textTargets.Count == 0)
        {
            throw new ArgumentException("At least one text node is required.", nameof(targets));
        }

        _fallback = _textTargets.Single(target => target.Node.Fallback);
    }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> messageList = PrepareMessages(messages);
        string? runnerTier = RunnerCallContext.Tier(options);
        string? runnerMachine = RunnerCallContext.Machine(options);
        PlanGateResult gate = runnerTier is null
            ? PlanGate.Evaluate(_planModeService.Effective, messageList, _planStore)
            : new PlanGateResult(PlanPhase.Off, null);
        // Non-streaming path isn't used by the AG-UI chat flow today, so it doesn't get
        // the "answered by" footer that GetStreamingResponseAsync appends.
        (FleetRouteTarget target, string routeReason) = await SelectTargetWithJournalAsync(messageList, gate, runnerTier, runnerMachine, cancellationToken);
        StepToolActivity? stepRound = RunnerCallContext.Activity(options);
        string? runnerRole = RunnerCallContext.Role(options);
        var carried = RunnerCallContext.TelemetryOf(options);
        options = RunnerCallContext.Strip(options);
        (IReadOnlyList<ChatMessage> sendMessages, ChatOptions? sendOptions) = FleetPlanModeInjection.ApplyPlanMode(messageList, options, gate, _readOnlyTools, _testFirst, _textTargets);
        sendOptions = ForRole(runnerRole, sendOptions);
        RecordRoute(target, gate, runnerTier, routeReason);
        sendMessages = StartAnswer(runnerRole, InjectContext(sendMessages, target.Node));
        ChatResponse response;
        try
        {
            using (RunnerCallContext.EnterTelemetry(carried))
            {
                response = await target.Client.GetResponseAsync(sendMessages, FleetVisionImages.StripToolsIfVision(target, sendOptions), cancellationToken);
            }
            RecordTiming(stepRound, OllamaTimings.From(response.RawRepresentation));
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _journal?.RecordError(_journal?.ActualNode ?? target.Node.Name, "response", exception.Message);
            throw;
        }

        string servedBy = _journal?.ActualNode ?? target.Node.Name;
        _journal?.RecordAssistantOutput(servedBy, response.Text ?? string.Empty,
            response.Messages.Sum(message => message.Contents.Count(content => content is FunctionCallContent)));

        foreach (ChatMessage message in response.Messages)
        {
            var asUpdate = new ChatResponseUpdate(message.Role, message.Contents);
            message.Contents = PlanGate.GuardCalls(asUpdate, gate, _readOnlyTools).Contents;
        }

        return response;
    }

    // Streams the answer from the chosen node: each update is guarded against plan-mode calls, then the answer is tagged with the node that served it.
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        StreamRequest request = ReadStreamRequest(messages, options);
        (FleetRouteTarget target, string routeReason) = await SelectTargetWithJournalAsync(request.Messages, request.Gate, request.Tier, request.Machine, cancellationToken);
        RoutedStream routed = RouteStreamRequest(request, target, routeReason, options);
        string route = routed.Route;
        OllamaCallTiming? timing = null;
        bool sawToolCall = false;
        bool responseFailed = false;
        int toolCallCount = 0;
        var outputText = new System.Text.StringBuilder();
        IAsyncEnumerator<ChatResponseUpdate>? stream = null;

        try
        {
            stream = OpenStream(routed, target, route, cancellationToken);

            while (true)
            {
                StreamRead read = await ReadStreamUpdateAsync(stream, routed.Carried, route, outputText, request.Messages.Count, cancellationToken);
                if (read.Ended)
                {
                    break;
                }

                if (read.Error is not null)
                {
                    responseFailed = true;
                    string notice = PartialAnswerNotice(_journal?.ActualNode ?? route);
                    outputText.Append(notice);
                    yield return new ChatResponseUpdate(ChatRole.Assistant, notice);
                    break;
                }

                timing = read.Timing ?? timing;
                ChatResponseUpdate guarded = GuardStreamUpdate(read.Update!, request.Gate, route);
                sawToolCall |= guarded.Contents.Any(content => content is FunctionCallContent);
                toolCallCount += guarded.Contents.Count(content => content is FunctionCallContent);
                if (_journal is not null && guarded.Text is { Length: > 0 } piece)
                {
                    outputText.Append(piece);
                }

                yield return guarded;
            }
        }
        finally
        {
            await DisposeStreamAsync(stream, route, outputText, cancellationToken);
        }

        string servedBy = RecordStreamedAnswer(routed.StepRound, timing, route, outputText.ToString(), toolCallCount);

        // Only tag the response actually shown to the user as final text, not a round
        // that's about to be followed by a tool call and another round of this loop.
        if (!sawToolCall)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, $"\n\n_— via {servedBy}_");
        }

        LogStreamCompleted(responseFailed, servedBy);
    }

    // Moves the stream on by one update, inside the runner's telemetry scope. A failure is recorded and returned to the caller
    // unless the caller cancelled, in which case it propagates as it always did.
    private async Task<StreamRead> ReadStreamUpdateAsync(IAsyncEnumerator<ChatResponseUpdate> stream, RunnerCallContext.Telemetry? carried,
        string route, System.Text.StringBuilder outputText, int messageCount, CancellationToken cancellationToken)
    {
        try
        {
            using (RunnerCallContext.EnterTelemetry(carried))
            {
                if (!await stream.MoveNextAsync())
                {
                    return new StreamRead(true, null, null, null);
                }
            }

            ChatResponseUpdate update = stream.Current;
            return new StreamRead(false, update, OllamaTimings.From(update.RawRepresentation), null);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            RecordStreamFailure(exception, route, outputText.ToString(), messageCount);
            return new StreamRead(false, null, null, exception);
        }
    }

    // Disposes the model's stream when the answer ends, early or not. A failure while disposing is recorded and rethrown.
    private async Task DisposeStreamAsync(IAsyncEnumerator<ChatResponseUpdate>? stream, string route, System.Text.StringBuilder outputText, CancellationToken cancellationToken)
    {
        if (stream is null)
        {
            return;
        }

        try
        {
            await stream.DisposeAsync();
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _journal?.RecordError(_journal?.ActualNode ?? route, "stream cleanup", exception.Message, outputText.ToString());
            throw;
        }
    }

    // One step of the model's stream: the end of it, the update read, its timing, or the error that stopped it.
    private sealed record StreamRead(bool Ended, ChatResponseUpdate? Update, OllamaCallTiming? Timing, Exception? Error);

    // Opens the model's stream inside the runner's telemetry scope. A failure here is recorded before it escapes.
    private IAsyncEnumerator<ChatResponseUpdate> OpenStream(RoutedStream routed, FleetRouteTarget target, string route, CancellationToken cancellationToken)
    {
        try
        {
            using (RunnerCallContext.EnterTelemetry(routed.Carried))
            {
                return target.Client.GetStreamingResponseAsync(
                    routed.SendMessages,
                    FleetVisionImages.StripToolsIfVision(target, routed.SendOptions),
                    cancellationToken).GetAsyncEnumerator(cancellationToken);
            }
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            _journal?.RecordError(_journal?.ActualNode ?? route, "stream setup", exception.Message);
            throw;
        }
    }

    private sealed record StreamRequest(IReadOnlyList<ChatMessage> Messages, string? Tier, string? Machine, PlanGateResult Gate);

    private sealed record RoutedStream(
        string Route,
        StepToolActivity? StepRound,
        RunnerCallContext.Telemetry? Carried,
        IReadOnlyList<ChatMessage> SendMessages,
        ChatOptions? SendOptions);

    // Runs before the target is chosen: the messages, the runner values and the plan gate. The gate can approve a plan,
    // so it is worked out once per request and routing and the tool filter must both see the same result.
    private StreamRequest ReadStreamRequest(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        IReadOnlyList<ChatMessage> messageList = PrepareMessages(messages);
        _logger.LogInformation(
            "Fleet request received: {MessageCount} messages, last role {LastRole}.",
            messageList.Count,
            messageList.Count > 0 ? messageList[^1].Role.ToString() : "none");

        string? runnerTier = RunnerCallContext.Tier(options);
        string? runnerMachine = RunnerCallContext.Machine(options);
        PlanGateResult gate = runnerTier is null
            ? PlanGate.Evaluate(_planModeService.Effective, messageList, _planStore)
            : new PlanGateResult(PlanPhase.Off, null);
        return new StreamRequest(messageList, runnerTier, runnerMachine, gate);
    }

    // Runs once the target is chosen: reads the runner values, applies plan mode, records the route and injects the context.
    private RoutedStream RouteStreamRequest(StreamRequest request, FleetRouteTarget target, string routeReason, ChatOptions? options)
    {
        StepToolActivity? stepRound = RunnerCallContext.Activity(options);
        string? runnerRole = RunnerCallContext.Role(options);
        RunnerCallContext.Telemetry? carried = RunnerCallContext.TelemetryOf(options);
        ChatOptions? strippedOptions = RunnerCallContext.Strip(options);

        (IReadOnlyList<ChatMessage> sendMessages, ChatOptions? sendOptions) = FleetPlanModeInjection.ApplyPlanMode(request.Messages, strippedOptions, request.Gate, _readOnlyTools, _testFirst, _textTargets);
        sendOptions = ForRole(runnerRole, sendOptions);
        RecordRoute(target, request.Gate, request.Tier, routeReason);
        sendMessages = StartAnswer(runnerRole, InjectContext(sendMessages, target.Node));
        return new RoutedStream(target.Node.Name, stepRound, carried, sendMessages, sendOptions);
    }

    private ChatResponseUpdate GuardStreamUpdate(ChatResponseUpdate update, PlanGateResult gate, string route) =>
        PlanGate.GuardCalls(
            update,
            gate,
            _readOnlyTools,
            tool => _logger.LogWarning(
                "Plan mode blocked a call to {Tool} from {FleetNode} ({PlanPhase} phase).",
                tool,
                route,
                gate.Phase));

    private void RecordStreamFailure(Exception exception, string route, string outputText, int messageCount)
    {
        string failedNode = _journal?.ActualNode ?? route;
        _journal?.RecordError(failedNode, "stream", exception.Message, outputText);
        _logger.LogError(
            exception,
            "Fleet request to {FleetNode} failed mid-stream after {MessageCount} messages.",
            failedNode,
            messageCount);
    }

    private static string PartialAnswerNotice(string failedNode) =>
        $"\n\n[Fleet stopped while {failedNode} was answering. The text above is partial, not a complete answer. Open Context for the error details, then retry.]";

    // Records the timing and the full answer text once the stream has ended, and returns the node that served it.
    private string RecordStreamedAnswer(StepToolActivity? stepRound, OllamaCallTiming? timing, string route, string outputText, int toolCallCount)
    {
        RecordTiming(stepRound, timing);
        string servedBy = _journal?.ActualNode ?? route;
        _journal?.RecordAssistantOutput(servedBy, outputText, toolCallCount);
        return servedBy;
    }

    private void LogStreamCompleted(bool responseFailed, string servedBy) =>
        _logger.LogInformation("Fleet request {CompletionState} via {FleetNode}.", responseFailed ? "stopped early" : "completed", servedBy);

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceType == typeof(FleetRoutingChatClient)
            ? this
            : _triageClient.GetService(serviceType, serviceKey);
    }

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

    private IReadOnlyList<ChatMessage> InjectContext(IReadOnlyList<ChatMessage> messages, FleetNodeDefinition node)
    {
        string? style = AgentStylePrompt.Build(node);
        string? injection = _journal?.BuildInjection(node.Name, style) ?? style;
        return ContextInjection.Apply(messages, injection);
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
    internal static IReadOnlyList<ChatMessage> StartAnswer(string? role, IReadOnlyList<ChatMessage> messages) =>
        role == PlanRunnerToolPolicy.FileRewriteRole
            ? [.. messages, new ChatMessage(ChatRole.Assistant, FileRewrite.AnswerStart)]
            : messages;

    // A rewrite is told only how to answer: the agent's own instructions describe tools it is not offered.
    internal static ChatOptions? ForRole(string? role, ChatOptions? options)
    {
        if (role != PlanRunnerToolPolicy.FileRewriteRole)
        {
            return options;
        }

        ChatOptions rewrite = options?.Clone() ?? new ChatOptions();
        rewrite.Instructions = FileRewrite.Instructions;
        return rewrite;
    }

    private static IReadOnlyList<ChatMessage> Materialize(IEnumerable<ChatMessage> messages) =>
        messages as IReadOnlyList<ChatMessage> ?? messages.ToArray();
}
