using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Works around an Ollama bug (ollama/ollama#18530, #18563): its qwen3-coder tool-call
/// parser only recognizes a literal &lt;tool_call&gt; opening tag, and under some prompt
/// conditions (a long system prompt, independent of how many tools are offered) the model
/// omits it - so Ollama gives up parsing and the raw
/// &lt;function=name&gt;&lt;parameter=x&gt;value&lt;/parameter&gt;&lt;/function&gt; text comes back
/// as plain assistant content with finish_reason "stop" instead of a structured
/// tool call. The tool silently never runs.
///
/// This decorator detects that exact leaked-text shape and repairs it into a real
/// FunctionCallContent, so the rest of the pipeline (ChatClientAgent's automatic
/// function-invocation loop) picks it up and executes it normally - same as if
/// Ollama had parsed it correctly in the first place. It only looks when the
/// request actually offered tools, and only acts on the specific leaked-marker
/// pattern, so it is a no-op for models that do not produce that text.
/// </summary>
internal sealed class ToolCallRescueChatClient : DelegatingChatClient
{
    private const string Marker = "<function=";
    private const int HoldbackLength = 9; // Marker.Length - 1: how much a chunk boundary could split

    private static readonly Regex FunctionPattern = new(
        @"<function=(?<name>[A-Za-z0-9_]+)>(?<body>.*)",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex ParameterPattern = new(
        @"<parameter=(?<name>[A-Za-z0-9_]+)>\s*(?<value>.*?)\s*(?=</parameter>|<parameter=|</function>|$)",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private readonly ILogger _logger;

    /// <summary>Wraps the inner client. The logger records each rescued call and each marker that could not be parsed.</summary>
    public ToolCallRescueChatClient(IChatClient innerClient, ILogger logger) : base(innerClient)
    {
        _logger = logger;
    }

    /// <summary>Gets the response and, when tools were offered, repairs any leaked tool-call text in its messages into a real tool call.</summary>
    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ChatResponse response = await InnerClient.GetResponseAsync(messages, options, cancellationToken);

        if (options?.Tools is not { Count: > 0 })
        {
            return response;
        }

        foreach (ChatMessage message in response.Messages)
        {
            if (message.Contents.Any(content => content is FunctionCallContent))
            {
                continue;
            }

            FunctionCallContent? rescued = TryRescue(message.Text);
            if (rescued is null)
            {
                continue;
            }

            LogRescue(rescued.Name);
            message.Contents = new List<AIContent> { rescued };
            response.FinishReason = ChatFinishReason.ToolCalls;
        }

        return response;
    }

    /// <summary>
    /// Streams the response. Text is forwarded as it arrives, except from a leaked tool-call marker on: that text is held back and
    /// repaired into a tool call when the stream ends.
    /// </summary>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (options?.Tools is not { Count: > 0 })
        {
            await foreach (ChatResponseUpdate update in InnerClient.GetStreamingResponseAsync(messages, options, cancellationToken))
            {
                yield return update;
            }
            yield break;
        }

        var state = new RescueStreamState();
        ChatResponseUpdate? lastUpdate = null;

        await foreach (ChatResponseUpdate update in InnerClient.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            lastUpdate = update;
            foreach (ChatResponseUpdate piece in RescuedPieces(state, update))
            {
                yield return piece;
            }
        }

        foreach (ChatResponseUpdate piece in FinishStream(state, lastUpdate))
        {
            yield return piece;
        }
    }

    // The pieces one update of the model's stream forwards now: its text without any leaked marker, which is held back
    // until it is complete. Runs synchronously, so the stream's order is the order of the updates.
    private static List<ChatResponseUpdate> RescuedPieces(RescueStreamState state, ChatResponseUpdate update)
    {
        string deltaText = update.Text;
        if (string.IsNullOrEmpty(deltaText))
        {
            return PiecesForNonTextUpdate(state, update);
        }

        if (state.Suppressing)
        {
            state.Suppressed.Append(deltaText);
            return [];
        }

        return PiecesForTextDelta(state, update, state.Carry + deltaText);
    }

    // Not a text delta (e.g. a real, already-structured tool call from a
    // well-behaved node/model) - nothing to rescue. Flush any held-back
    // text first so nothing is silently dropped, then pass this through.
    private static List<ChatResponseUpdate> PiecesForNonTextUpdate(RescueStreamState state, ChatResponseUpdate update)
    {
        var pieces = new List<ChatResponseUpdate>();
        if (state.Carry.Length > 0)
        {
            pieces.Add(TextFrom(update, state.TakeCarry()));
        }

        pieces.Add(update);
        return pieces;
    }

    // Text before the first marker is forwarded; from the marker on, the text is collected for repair instead.
    private static List<ChatResponseUpdate> PiecesForTextDelta(RescueStreamState state, ChatResponseUpdate update, string combined)
    {
        int markerIndex = combined.IndexOf(Marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            string toForward = state.Hold(combined);
            return toForward.Length > 0 ? [TextFrom(update, toForward)] : [];
        }

        var pieces = new List<ChatResponseUpdate>();
        if (markerIndex > 0)
        {
            pieces.Add(TextFrom(update, combined[..markerIndex]));
        }

        state.StartSuppressing(combined[markerIndex..]);
        return pieces;
    }

    // What is left once the model's stream has ended: text still held back, or a collected marker that is repaired
    // into a tool call or, when it cannot be parsed, forwarded as the raw text.
    private IEnumerable<ChatResponseUpdate> FinishStream(RescueStreamState state, ChatResponseUpdate? lastUpdate)
    {
        if (!state.Suppressing)
        {
            if (state.Carry.Length > 0)
            {
                yield return TextFrom(lastUpdate, state.TakeCarry());
            }

            yield break;
        }

        string rawTail = state.Suppressed.ToString();
        FunctionCallContent? rescued = TryRescue(rawTail);
        if (rescued is null)
        {
            // Couldn't parse it after all - forward the raw text so the failure is at
            // least visible instead of silently disappearing.
            LogUnparsedMarker();
            yield return TextFrom(lastUpdate, rawTail);
            yield break;
        }

        LogRescue(rescued.Name);
        yield return ToolCallFrom(lastUpdate, rescued);
    }

    private void LogRescue(string toolName) =>
        _logger.LogWarning(
            "Rescued a leaked tool call ({ToolName}) that Ollama's parser failed to structure - see ollama/ollama#18530.",
            toolName);

    private void LogUnparsedMarker() =>
        _logger.LogWarning(
            "Detected a leaked tool-call marker ('<function=') but could not parse it as a tool call; forwarding the raw text instead.");

    // A text piece that carries the role and identifiers of the update it was cut from.
    private static ChatResponseUpdate TextFrom(ChatResponseUpdate? source, string text) =>
        new(source?.Role, text)
        {
            ResponseId = source?.ResponseId,
            MessageId = source?.MessageId,
            RawRepresentation = source?.RawRepresentation
        };

    // The repaired tool call, marked as finished with a tool call, from the same source as TextFrom.
    private static ChatResponseUpdate ToolCallFrom(ChatResponseUpdate? source, FunctionCallContent call) =>
        new(source?.Role, new List<AIContent> { call })
        {
            ResponseId = source?.ResponseId,
            MessageId = source?.MessageId,
            RawRepresentation = source?.RawRepresentation,
            FinishReason = ChatFinishReason.ToolCalls
        };

    /// <summary>Parses a leaked tool call from the text, or returns null when the text holds no complete call.</summary>
    internal static FunctionCallContent? TryRescue(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains(Marker, StringComparison.Ordinal))
        {
            return null;
        }

        Match functionMatch = FunctionPattern.Match(text);
        if (!functionMatch.Success)
        {
            return null;
        }

        string name = functionMatch.Groups["name"].Value;
        string body = functionMatch.Groups["body"].Value;

        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (Match parameterMatch in ParameterPattern.Matches(body))
        {
            arguments[parameterMatch.Groups["name"].Value] = parameterMatch.Groups["value"].Value.Trim();
        }

        return new FunctionCallContent(
            callId: $"rescued-{Guid.NewGuid():N}",
            name: name,
            arguments: arguments);
    }

    // What the streaming path holds between chunks: text kept back because it could be the start of a split marker,
    // and, once a marker has begun, the raw text of that marker while it is collected.
    private sealed class RescueStreamState
    {
        public string Carry { get; private set; } = "";

        public bool Suppressing { get; private set; }

        public StringBuilder Suppressed { get; } = new();

        public string TakeCarry()
        {
            string carry = Carry;
            Carry = "";
            return carry;
        }

        // Keeps back the last few characters and returns the rest, which is safe to forward now.
        public string Hold(string combined)
        {
            if (combined.Length <= HoldbackLength)
            {
                Carry = combined;
                return "";
            }

            Carry = combined[^HoldbackLength..];
            return combined[..^HoldbackLength];
        }

        public void StartSuppressing(string fromMarker)
        {
            Suppressing = true;
            Suppressed.Append(fromMarker);
            Carry = "";
        }
    }
}
