using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// The streamed answer: the request is routed, the node's stream is read update by update with the plan-mode guard applied,
/// and the answer is recorded and tagged with the node that served it once it ends.
/// </summary>
internal sealed partial class FleetRoutingChatClient
{
    /// <summary>
    /// Streams the answer from the chosen node. Each update is guarded against plan-mode calls, and a final answer ends with a
    /// line naming the node that served it.
    /// </summary>
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        RoutingRequest request = ReadStreamRequest(messages, options);
        (FleetRouteTarget target, string routeReason) = await SelectTargetWithJournalAsync(request.Messages, request.Gate, request.Tier, request.Machine, cancellationToken);
        RoutedStream routed = RouteRequest(request, target, routeReason, options);
        string route = routed.Route;
        var tally = new StreamTally();
        await foreach (ChatResponseUpdate update in StreamUpdatesAsync(request, routed, target, tally, cancellationToken))
        {
            yield return update;
        }

        string servedBy = RecordStreamedAnswer(routed.StepRound, tally.Timing, route, tally.Text.ToString(), tally.ToolCallIds.Count);
        _toolCallOwners.Remember(tally.ToolCallIds, servedBy);

        // Only tag the response actually shown to the user as final text, not a round
        // that's about to be followed by a tool call and another round of this loop.
        if (!tally.SawToolCall)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, $"\n\n_— via {servedBy}_");
        }

        LogStreamCompleted(tally.ResponseFailed, servedBy);
    }

    // Reads the chosen node's stream update by update until it ends or fails. The stream is disposed when the answer ends, early or not.
    private async IAsyncEnumerable<ChatResponseUpdate> StreamUpdatesAsync(RoutingRequest request, RoutedStream routed, FleetRouteTarget target,
        StreamTally tally, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string route = routed.Route;
        IAsyncEnumerator<ChatResponseUpdate>? stream = null;

        try
        {
            stream = OpenStream(routed, target, route, cancellationToken);

            while (true)
            {
                StreamRead read = await ReadStreamUpdateAsync(stream, routed, tally.Text, request.Messages.Count, cancellationToken);
                if (read.Ended)
                {
                    break;
                }

                if (read.Error is not null)
                {
                    yield return FailedStreamNotice(tally, route);
                    break;
                }

                tally.Timing = read.Timing ?? tally.Timing;
                ChatResponseUpdate guarded = GuardStreamUpdate(read.Update!, request.Gate, route);
                tally.Add(guarded, journaled: _journal is not null);
                yield return guarded;
            }
        }
        finally
        {
            await DisposeStreamAsync(stream, route, tally.Text, cancellationToken);
        }
    }

    // The answer was cut short: its text gets a notice naming the node that was serving it.
    private ChatResponseUpdate FailedStreamNotice(StreamTally tally, string route)
    {
        tally.ResponseFailed = true;
        string notice = PartialAnswerNotice(_journal?.ActualNode ?? route);
        tally.Text.Append(notice);
        return new ChatResponseUpdate(ChatRole.Assistant, notice);
    }

    // What a streamed answer leaves for its record once it ends: the text, the model's timing and the tool calls it made.
    private sealed class StreamTally
    {
        public StringBuilder Text { get; } = new();

        public OllamaCallTiming? Timing { get; set; }

        public bool ResponseFailed { get; set; }

        public List<string> ToolCallIds { get; } = [];

        public bool SawToolCall => ToolCallIds.Count > 0;

        // The update's text joins the answer's text when the journal records it; its tool calls are noted either way.
        public void Add(ChatResponseUpdate update, bool journaled)
        {
            ToolCallIds.AddRange(update.Contents.OfType<FunctionCallContent>().Select(call => call.CallId));
            if (journaled && update.Text is { Length: > 0 } piece)
            {
                Text.Append(piece);
            }
        }
    }

    // Moves the stream on by one update, inside the runner's telemetry scope. A failure is recorded and returned to the caller
    // unless the caller cancelled, in which case it propagates as it always did.
    private async Task<StreamRead> ReadStreamUpdateAsync(
        IAsyncEnumerator<ChatResponseUpdate> stream,
        RoutedStream routed,
        StringBuilder outputText,
        int messageCount,
        CancellationToken cancellationToken)
    {
        try
        {
            using (RunnerCallContext.EnterTelemetry(routed.Carried))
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
            RecordStreamFailure(exception, routed.Route, outputText.ToString(), messageCount);
            return new StreamRead(false, null, null, exception);
        }
    }

    // Disposes the model's stream when the answer ends, early or not. A failure while disposing is recorded and rethrown.
    private async Task DisposeStreamAsync(IAsyncEnumerator<ChatResponseUpdate>? stream, string route, StringBuilder outputText, CancellationToken cancellationToken)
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

    // Runs before the target is chosen: the messages, the runner values and the plan gate. The gate can approve a plan,
    // so it is worked out once per request and routing and the tool filter must both see the same result.
    private RoutingRequest ReadStreamRequest(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        IReadOnlyList<ChatMessage> messageList = PrepareMessages(messages);
        _logger.LogInformation(
            "Fleet request received: {MessageCount} messages, last role {LastRole}.",
            messageList.Count,
            messageList.Count > 0 ? messageList[^1].Role.ToString() : "none");

        string? runnerTier = RunnerCallContext.Tier(options);
        string? runnerMachine = RunnerCallContext.Machine(options);
        return new RoutingRequest(messageList, runnerTier, runnerMachine, PlanGateFor(messageList, runnerTier));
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
}
