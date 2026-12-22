using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Puts num_ctx on every request: enough for this request (its messages, instructions and tool list, plus room for
/// the answer), in a few fixed sizes, at most the machine's maximum and what the model was trained for. Asking only for
/// what is needed keeps a model in graphics memory on a small card (measured: rnj-1 on a 6 GB card fits at 8K but spills
/// to the processor at 32K and takes minutes per call). A size, once used, is kept for twenty minutes so a conversation
/// that grows does not make Ollama reload the model at every step down and up.
/// </summary>
internal sealed partial class ContextSizeChatClient(IChatClient inner, HttpClient http, ILogger logger, ContextSizeSettings settings) : DelegatingChatClient(inner)
{
    /// <summary>The smallest window a request asks for; the health probe asks for it when nothing is loaded.</summary>
    internal const int SmallestSize = ContextLimits.SmallestSize;

    private static readonly int[] Sizes = [SmallestSize, 12288, 16384, 24576, 32768, 49152, 65536, 98304, 131072, 196608, 262144];
    private static readonly TimeSpan KeepSize = TimeSpan.FromMinutes(20);
    /// <summary>The most tokens one answer may use; it is also the room kept for the answer in every request.</summary>
    internal const int MaxAnswerTokens = 4096;

    /// <summary>
    /// Characters per token used to estimate a prompt's size. Measured on fleet traffic with a Qwen tokenizer: tool calls and
    /// results, full of Windows paths and JSON, run 2.57 characters per token; code about 3.75, prose about 4.1. Estimating at
    /// 2.5 keeps the worst case in the window.
    /// </summary>
    internal const double CharactersPerToken = 2.5;

    /// <summary>How close to the window's end a prompt must come to count as full, leaving no room for the answer.</summary>
    internal const int FullMargin = MaxAnswerTokens / 2;

    // The estimate is corrected by what the server counted. Measured over 236 requests of one plan: the real size was 0.67 to
    // 0.78 of the estimate, so a 16384-token window was used by half. The highest of the recent counts decides, with a margin,
    // and never less than the floor: a count lower than that is not believed.
    private const int RememberedCounts = 16;
    private const double CountMargin = 1.08;
    private const double LeastScale = 0.75;
    private const double MostScale = 4.0;

    // A prompt smaller than this teaches nothing: the server's own wrapping of the messages and tools is most of it.
    private const int SmallestLesson = 2_000;

    private readonly object _gate = new();
    private int? _modelMaximum;
    private bool _looked;
    private int _kept;
    private DateTimeOffset _keptUntil;
    private readonly Queue<double> _counts = new(); // Real size over estimate, newest last. Guarded by _gate.
    private double _scale = 1.0; // Guarded by _gate.
    private readonly string model = settings.Model;
    private readonly int maximum = settings.Maximum;
    private readonly bool thinkingOff = settings.ThinkingOff;
    private readonly bool processorOnly = settings.ProcessorOnly;
    private readonly string? nodeName = settings.NodeName;
    private readonly IContextWindowFitter _fitter = settings.Fitter ?? ClassicContextWindowFitter.Instance;
    private SentRequest? _lastSent; // Guarded by _gate.

    /// <summary>The most recent messages that stay whole when a conversation is shortened: the model is in the middle of them.</summary>
    internal const int KeepRecentMessages = 6;

    /// <summary>A request ready to send: its options, its estimated size, the window it asks for, and the messages actually sent.</summary>
    internal sealed record Sized(ChatOptions Options, int Estimate, int Size, bool Chosen, IReadOnlyList<ChatMessage> Messages, bool FollowedShortening = false,
        int Ceiling = 0, bool Cut = false);

    /// <summary>How many times in a row a refused request is made smaller and sent again.</summary>
    private const int MaxRefusals = 3;

    // A text shorter than this is never cut: it is not what makes a prompt too long.
    private const int ShortestCut = 2_000;

    // Diagnostics only. The last request sent, as one hash per message rather than the messages themselves, so that the next
    // request can say how much of its start it shares with this one.
    private sealed record SentRequest(int[] Fingerprints, int Estimate, int Size, DateTimeOffset SentAt);

    // One request on its way to the model, with what is reported about it if it fails or follows a shortening.
    private sealed record Attempt(Sized Prepared, int SharedPrefix, string Previous, Stopwatch Clock);

    /// <summary>What an estimate for this machine is multiplied by to get the room to ask for (1 until a prompt was counted).</summary>
    internal double Scale
    {
        get
        {
            lock (_gate)
            {
                return _scale;
            }
        }
    }

    /// <summary>Sends a request and returns the answer. The window is sized to the request; when the answer filled its window, the request is asked again with the bigger window.</summary>
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> list = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
        Sized prepared = await PrepareAsync(list, options, cancellationToken);
        (ChatResponse response, Sized sized) = await AskUntilItFitsAsync(prepared, cancellationToken);
        if (!Observe(sized, response.Usage))
        {
            return response;
        }

        // The answer came from a prompt that filled its window: ask again with the bigger window it turned out to need.
        Sized bigger = await PrepareAsync(list, options, cancellationToken);
        if (bigger.Size <= sized.Size)
        {
            return response;
        }

        logger.LogWarning("Asking {Model} again with {Size} tokens of context instead of {Previous}.", model, bigger.Size, sized.Size);
        (response, bigger) = await AskUntilItFitsAsync(bigger, cancellationToken);
        Observe(bigger, response.Usage);
        return response;
    }

    // Sends the request, and while the server refuses it as too long, a smaller one. Returns the answer with what was sent.
    private async Task<(ChatResponse Response, Sized Sent)> AskUntilItFitsAsync(Sized sized, CancellationToken cancellationToken)
    {
        for (int refusals = 1; ; refusals++)
        {
            try
            {
                return (await AskAsync(sized, cancellationToken), sized);
            }
            catch (Exception exception) when (refusals <= MaxRefusals && IsPromptRefused(exception))
            {
                if (await SmallerAsync(sized, exception, cancellationToken) is not { } smaller)
                {
                    throw;
                }

                sized = smaller;
            }
        }
    }

    /// <summary>Whether the server refused the request because the prompt is longer than its window (both wordings seen).</summary>
    internal static bool IsPromptRefused(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains("longer than the context length", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("exceeds the available context size", StringComparison.OrdinalIgnoreCase) ||
                current.Message.Contains("exceed_context_size_error", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The size the server says a refused prompt had, or null when its wording gives none.</summary>
    internal static int? RefusedSize(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            Match said = RefusedTokens().Match(current.Message);
            if (said.Success && int.TryParse(said.Groups[1].Value, out int tokens))
            {
                return tokens;
            }
        }

        return null;
    }

    [GeneratedRegex(@"request \((\d+) tokens\) exceeds")]
    private static partial Regex RefusedTokens();

    /// <summary>
    /// The last resort, for a prompt the server refused: the longest text that is not the system's loses its middle, again and
    /// again until the estimate is within the budget. The task (the first user message) goes last, and keeps its start and its
    /// end like the others. A tool call is never changed (see FitToWindow). The caller's list and messages are not changed.
    /// </summary>
    internal static IReadOnlyList<ChatMessage> CutToFit(IReadOnlyList<ChatMessage> messages, ChatOptions? options, int budgetTokens)
    {
        List<ChatMessage> cut = [.. messages];
        int task = cut.FindIndex(message => message.Role == ChatRole.User);
        while (EstimateTokens(cut, options) is var estimate && estimate > budgetTokens)
        {
            int excess = (int)Math.Min(int.MaxValue, (estimate - (long)budgetTokens) * CharactersPerToken);
            if (!CutLongest(cut, index => index != task, excess) && !CutLongest(cut, index => index == task, excess))
            {
                break;
            }
        }

        return cut;
    }
}
