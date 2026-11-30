using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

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
        string? runnerTier = RunnerTier(options);
        string? runnerMachine = RunnerMachine(options);
        PlanGateResult gate = runnerTier is null
            ? PlanGate.Evaluate(_planModeService.Effective, messageList, _planStore)
            : new PlanGateResult(PlanPhase.Off, null);
        // Non-streaming path isn't used by the AG-UI chat flow today, so it doesn't get
        // the "answered by" footer that GetStreamingResponseAsync appends.
        (FleetRouteTarget target, string routeReason) = await SelectTargetWithJournalAsync(messageList, gate, runnerTier, runnerMachine, cancellationToken);
        StepToolActivity? stepRound = StepRound(options);
        string? runnerRole = RunnerRole(options);
        options = StripRunnerKey(options);
        (IReadOnlyList<ChatMessage> sendMessages, ChatOptions? sendOptions) = FleetPlanModeInjection.ApplyPlanMode(messageList, options, gate, _readOnlyTools, _testFirst, _textTargets);
        sendOptions = ForRole(runnerRole, sendOptions);
        RecordRoute(target, gate, runnerTier, routeReason);
        sendMessages = StartAnswer(runnerRole, InjectContext(sendMessages, target.Node));
        ChatResponse response;
        try
        {
            response = await target.Client.GetResponseAsync(sendMessages, FleetVisionImages.StripToolsIfVision(target, sendOptions), cancellationToken);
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

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> messageList = PrepareMessages(messages);
        _logger.LogInformation(
            "Fleet request received: {MessageCount} messages, last role {LastRole}.",
            messageList.Count,
            messageList.Count > 0 ? messageList[^1].Role.ToString() : "none");

        // Worked out once per request: it can approve a plan (an approval word from the user), so
        // routing and the tool filter must both see the same result.
        string? runnerTier = RunnerTier(options);
        string? runnerMachine = RunnerMachine(options);
        PlanGateResult gate = runnerTier is null
            ? PlanGate.Evaluate(_planModeService.Effective, messageList, _planStore)
            : new PlanGateResult(PlanPhase.Off, null);
        (FleetRouteTarget target, string routeReason) = await SelectTargetWithJournalAsync(messageList, gate, runnerTier, runnerMachine, cancellationToken);
        string route = target.Node.Name;
        StepToolActivity? stepRound = StepRound(options);
        OllamaCallTiming? timing = null;
        string? runnerRole = RunnerRole(options);
        options = StripRunnerKey(options);

        (IReadOnlyList<ChatMessage> sendMessages, ChatOptions? sendOptions) = FleetPlanModeInjection.ApplyPlanMode(messageList, options, gate, _readOnlyTools, _testFirst, _textTargets);
        sendOptions = ForRole(runnerRole, sendOptions);
        RecordRoute(target, gate, runnerTier, routeReason);
        sendMessages = StartAnswer(runnerRole, InjectContext(sendMessages, target.Node));

        bool sawToolCall = false;
        bool responseFailed = false;
        int toolCallCount = 0;
        var outputText = new System.Text.StringBuilder();
        IAsyncEnumerator<ChatResponseUpdate>? stream = null;

        try
        {
            try
            {
                stream = target.Client.GetStreamingResponseAsync(
                    sendMessages,
                    FleetVisionImages.StripToolsIfVision(target, sendOptions),
                    cancellationToken).GetAsyncEnumerator(cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                _journal?.RecordError(_journal?.ActualNode ?? route, "stream setup", exception.Message);
                throw;
            }

            while (true)
            {
                ChatResponseUpdate update = null!;
                Exception? streamError = null;
                try
                {
                    if (!await stream.MoveNextAsync())
                    {
                        break;
                    }

                    update = stream.Current;
                    timing = OllamaTimings.From(update.RawRepresentation) ?? timing;
                }
                catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                {
                    string failedNode = _journal?.ActualNode ?? route;
                    _journal?.RecordError(failedNode, "stream", exception.Message, outputText.ToString());
                    _logger.LogError(
                        exception,
                        "Fleet request to {FleetNode} failed mid-stream after {MessageCount} messages.",
                        failedNode,
                        messageList.Count);
                    streamError = exception;
                }

                if (streamError is not null)
                {
                    responseFailed = true;
                    string failedNode = _journal?.ActualNode ?? route;
                    string notice = $"\n\n[Fleet stopped while {failedNode} was answering. The text above is partial, not a complete answer. Open Context for the error details, then retry.]";
                    outputText.Append(notice);
                    yield return new ChatResponseUpdate(ChatRole.Assistant, notice);
                    break;
                }

                ChatResponseUpdate guarded = PlanGate.GuardCalls(
                    update,
                    gate,
                    _readOnlyTools,
                    tool => _logger.LogWarning(
                        "Plan mode blocked a call to {Tool} from {FleetNode} ({PlanPhase} phase).",
                        tool,
                        route,
                        gate.Phase));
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
            if (stream is not null)
            {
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
        }

        RecordTiming(stepRound, timing);
        string servedBy = _journal?.ActualNode ?? route;
        _journal?.RecordAssistantOutput(servedBy, outputText.ToString(), toolCallCount);

        // Only tag the response actually shown to the user as final text, not a round
        // that's about to be followed by a tool call and another round of this loop.
        if (!sawToolCall)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, $"\n\n_— via {servedBy}_");
        }

        _logger.LogInformation("Fleet request {CompletionState} via {FleetNode}.", responseFailed ? "stopped early" : "completed", servedBy);
    }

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

    private static string? RunnerTier(ChatOptions? options) =>
        options?.AdditionalProperties is { } properties &&
        properties.TryGetValue(RunnerTierKey, out object? value) &&
        value is string tier
            ? tier
            : null;

    private static string? RunnerMachine(ChatOptions? options) =>
        options?.AdditionalProperties is { } properties &&
        properties.TryGetValue(RunnerMachineKey, out object? value) &&
        value is string machine &&
        !string.IsNullOrWhiteSpace(machine)
            ? machine
            : null;

    internal static string? RunnerRole(ChatOptions? options) =>
        options?.AdditionalProperties is { } properties &&
        properties.TryGetValue(RunnerRoleKey, out object? value) &&
        value is string role &&
        !string.IsNullOrWhiteSpace(role)
            ? role
            : null;

    internal static bool WebOffered(ChatOptions? options) =>
        options?.AdditionalProperties is { } properties &&
        properties.TryGetValue(RunnerWebKey, out object? value) &&
        value is true;

    internal static bool DisputeOffered(ChatOptions? options) =>
        options?.AdditionalProperties is { } properties &&
        properties.TryGetValue(RunnerDisputeKey, out object? value) &&
        value is true;

    // The plan step's round, if this call is part of one: it adds up what Ollama reports for each call (see StepToolActivity.DescribeModelCalls).
    // Read here because the key is taken off the options before the node sees them.
    private static StepToolActivity? StepRound(ChatOptions? options) =>
        options?.AdditionalProperties?.TryGetValue(StepToolActivity.Key, out object? activity) == true ? activity as StepToolActivity : null;

    private static void RecordTiming(StepToolActivity? stepRound, OllamaCallTiming? timing)
    {
        if (stepRound is not null && timing is { } reported)
        {
            stepRound.RecordModelCall(reported);
        }
    }

    // The key is for this class only; do not pass it on to the model's API.
    private static ChatOptions? StripRunnerKey(ChatOptions? options)
    {
        if (options?.AdditionalProperties is null ||
            (!options.AdditionalProperties.ContainsKey(RunnerTierKey) && !options.AdditionalProperties.ContainsKey(RunnerMachineKey) &&
             !options.AdditionalProperties.ContainsKey(RunnerRoleKey) && !options.AdditionalProperties.ContainsKey(RunnerDisputeKey) &&
             !options.AdditionalProperties.ContainsKey(RunnerWebKey) && !options.AdditionalProperties.ContainsKey(StepToolActivity.Key)))
        {
            return options;
        }

        ChatOptions cleaned = options.Clone();
        cleaned.AdditionalProperties!.Remove(RunnerTierKey);
        cleaned.AdditionalProperties.Remove(RunnerMachineKey);
        cleaned.AdditionalProperties.Remove(RunnerRoleKey);
        cleaned.AdditionalProperties.Remove(RunnerDisputeKey);
        cleaned.AdditionalProperties.Remove(RunnerWebKey);
        cleaned.AdditionalProperties.Remove(StepToolActivity.Key);
        return cleaned;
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
