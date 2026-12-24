using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Keeps a conversation within the context of a server that has a fixed one and refuses what is longer. Strata is such a server: it
/// never cuts a request, so a plan step that read many files was refused, sent again unchanged and refused again until its retries
/// were spent. Here the conversation is shortened with the fleet's own policy before it is sent, and a refused one is sent again
/// shorter. The size estimate is corrected by the token counts the server reports, in its answers and in its refusals.
/// </summary>
/// <param name="innerClient">The client that talks to the engine.</param>
/// <param name="fitter">The policy that shortens a conversation.</param>
/// <param name="contextLength">The context the machine's settings name; a refusal that names a smaller one lowers it.</param>
/// <param name="model">The model's name in the log.</param>
/// <param name="logger">Where a shortening is logged.</param>
internal sealed partial class EngineContextFitChatClient(IChatClient innerClient, IContextWindowFitter fitter, int contextLength, string model, ILogger logger)
    : DelegatingChatClient(innerClient)
{
    private const int MaxRefusals = 3;
    private const int RememberedCounts = 16;
    private const double CountMargin = 1.05;
    private const double LeastScale = 0.75;
    private const double MostScale = 4.0;

    // A prompt smaller than this teaches nothing: the server's own wrapping of the messages is most of it.
    private const int SmallestLesson = 2_000;

    private readonly object _gate = new();
    private readonly Queue<double> _counts = new(); // Real size over estimate, newest last. Guarded by _gate.
    private int _context = contextLength; // Guarded by _gate.

    private sealed record Limits(int Context, double Scale)
    {
        // The most tokens a prompt may take: the rest is left for the answer, never more than half of a small context.
        public int Budget => Context - Math.Min(ContextSizeChatClient.MaxAnswerTokens, Context / 2);
    }

    /// <inheritdoc/>
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> sent = await FitAsync(messages, options, cancellationToken);
        for (int refusals = 1; ; refusals++)
        {
            try
            {
                ChatResponse response = await base.GetResponseAsync(sent, options, cancellationToken);
                LearnFromAnswer(sent, options, response.Usage);
                return response;
            }
            catch (Exception exception) when (refusals <= MaxRefusals && IsRefused(exception))
            {
                if (await ShorterAsync(sent, options, exception, cancellationToken) is not { } shorter)
                {
                    throw;
                }

                sent = shorter;
            }
        }
    }

    /// <inheritdoc/>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> fitted = await FitAsync(messages, options, cancellationToken);
        (IAsyncEnumerator<ChatResponseUpdate> opened, IReadOnlyList<ChatMessage> sent, bool more) = await OpenStreamAsync(fitted, options, cancellationToken);
        await using IAsyncEnumerator<ChatResponseUpdate> updates = opened;
        UsageDetails? usage = null;
        while (more)
        {
            usage = updates.Current.Contents.OfType<UsageContent>().LastOrDefault()?.Details ?? usage;
            yield return updates.Current;
            more = await updates.MoveNextAsync();
        }

        LearnFromAnswer(sent, options, usage);
    }

    // Reads up to the first update, which is where a refusal shows: nothing has been passed on yet, so a shorter request can take its place.
    private async Task<(IAsyncEnumerator<ChatResponseUpdate> Updates, IReadOnlyList<ChatMessage> Sent, bool More)> OpenStreamAsync(
        IReadOnlyList<ChatMessage> sent, ChatOptions? options, CancellationToken cancellationToken)
    {
        for (int refusals = 1; ; refusals++)
        {
            IAsyncEnumerator<ChatResponseUpdate> updates = base.GetStreamingResponseAsync(sent, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            try
            {
                return (updates, sent, await updates.MoveNextAsync());
            }
            catch (Exception exception)
            {
                await updates.DisposeAsync();
                if (refusals > MaxRefusals || !IsRefused(exception) ||
                    await ShorterAsync(sent, options, exception, cancellationToken) is not { } shorter)
                {
                    throw;
                }

                sent = shorter;
            }
        }
    }

    private async Task<IReadOnlyList<ChatMessage>> FitAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        IReadOnlyList<ChatMessage> list = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
        Limits limits = ReadLimits();
        IReadOnlyList<ChatMessage> fitted = await fitter.FitAsync(list, options, limits.Budget, limits.Scale, cancellationToken);
        if (!ReferenceEquals(fitted, list))
        {
            logger.LogInformation("A conversation with {Model} was shortened from about {Before} to {After} tokens to fit its context of {Context}.",
                model, Scaled(list, options, limits), Scaled(fitted, options, limits), limits.Context);
        }

        return fitted;
    }

    // What to send after a refusal: always shorter than what was refused, by at least a tenth. Null when nothing can go.
    private async Task<IReadOnlyList<ChatMessage>?> ShorterAsync(IReadOnlyList<ChatMessage> refused, ChatOptions? options, Exception refusal,
        CancellationToken cancellationToken)
    {
        int before = ContextSizeChatClient.EstimateTokens(refused, options);
        LearnFromRefusal(before, refusal);
        Limits limits = ReadLimits();
        int target = (int)Math.Min(before * 0.9, limits.Budget / limits.Scale);
        IReadOnlyList<ChatMessage> shorter = await fitter.FitAsync(refused, options, (int)(target * limits.Scale), limits.Scale, cancellationToken);
        shorter = ContextSizeChatClient.CutToFit(shorter, options, target);
        int after = ContextSizeChatClient.EstimateTokens(shorter, options);
        if (after >= before)
        {
            return null;
        }

        logger.LogWarning("{Model} refused a conversation as longer than its context of {Context} tokens: sending it again, cut from about {Before} to {After}.",
            model, limits.Context, (int)(before * limits.Scale), (int)(after * limits.Scale));
        return shorter;
    }

    private void LearnFromAnswer(IReadOnlyList<ChatMessage> sent, ChatOptions? options, UsageDetails? usage)
    {
        int estimate = ContextSizeChatClient.EstimateTokens(sent, options);
        if (usage?.InputTokenCount is long tokens and > 0 && estimate >= SmallestLesson)
        {
            Learn((double)tokens / estimate);
        }
    }

    private void LearnFromRefusal(int estimate, Exception refusal)
    {
        string said = RefusalText(refusal)!;
        if (Number(ContextSize().Match(said)) is { } context)
        {
            lock (_gate)
            {
                _context = Math.Min(_context, context);
            }
        }

        if (Number(PromptSize().Match(said)) is { } prompt && estimate > 0)
        {
            Learn((double)prompt / estimate);
        }
    }

    private void Learn(double ratio)
    {
        lock (_gate)
        {
            _counts.Enqueue(ratio);
            if (_counts.Count > RememberedCounts)
            {
                _counts.Dequeue();
            }
        }
    }

    // The highest of the recent counts decides, with a margin. Until the first count the estimate, which errs high, is taken as it is.
    private Limits ReadLimits()
    {
        lock (_gate)
        {
            return new Limits(_context, _counts.Count == 0 ? 1.0 : Math.Clamp(_counts.Max() * CountMargin, LeastScale, MostScale));
        }
    }

    private static int Scaled(IReadOnlyList<ChatMessage> messages, ChatOptions? options, Limits limits) =>
        (int)(ContextSizeChatClient.EstimateTokens(messages, options) * limits.Scale);

    private static bool IsRefused(Exception exception) => RefusalText(exception) is not null;

    private static string? RefusalText(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains("exceeds the context window", StringComparison.OrdinalIgnoreCase))
            {
                return current.Message;
            }
        }

        return null;
    }

    private static int? Number(Match match) =>
        match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number > 0 ? number : null;

    [GeneratedRegex(@"prompt \((\d+) tokens\)")]
    private static partial Regex PromptSize();

    // "in the context (24576)" or "of the 24576-token context".
    [GeneratedRegex(@"(?:context \(|of the )(\d+)(?:\)|-token)")]
    private static partial Regex ContextSize();
}
