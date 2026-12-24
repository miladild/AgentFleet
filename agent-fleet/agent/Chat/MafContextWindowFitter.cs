#pragma warning disable MAAI001

using Microsoft.Agents.AI.Compaction;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet;

/// <summary>
/// Two context-window fitting policies built on Microsoft.Agents.AI's compaction library.
/// Both strategies remove oldest non-system groups and optionally collapse tool calls, keeping system messages
/// and the first user message (the task) whole. Compaction happens in quantized steps to keep the start of the
/// conversation unchanged between calls, so Ollama's prompt cache can help.
/// </summary>
internal sealed class MafContextWindowFitter : IContextWindowFitter
{
    private int _fallbackCount = 0;
    private int _fallbackLogged = 0;
    private readonly bool _collapseToolResults;
    private readonly ILogger _logger;
    private readonly Func<CompactionStrategy, IEnumerable<ChatMessage>, ILogger, CancellationToken, Task<IEnumerable<ChatMessage>>> _compactAsync;

    /// <summary>The policy's name: maf-collapse when tool results are collapsed, maf-truncate otherwise.</summary>
    public string Name => _collapseToolResults ? "maf-collapse" : "maf-truncate";

    /// <summary>Incremented when MAF throws and we fall back to the classic policy.</summary>
    internal int FallbackCount => _fallbackCount;

    /// <summary>
    /// For testing: inject a custom compaction function (defaults to CompactionProvider.CompactAsync).
    /// Allows tests to force failures to verify fallback behavior.
    /// </summary>
    public Func<CompactionStrategy, IEnumerable<ChatMessage>, ILogger, CancellationToken, Task<IEnumerable<ChatMessage>>>? CompactAsyncOverride { get; init; }

    /// <summary>
    /// Creates the fitter. When collapseToolResults is true, tool calls and their results are collapsed into short lines before
    /// whole groups are dropped; otherwise whole groups are dropped only.
    /// </summary>
    public MafContextWindowFitter(
        bool collapseToolResults,
        ILogger? logger = null)
    {
        _collapseToolResults = collapseToolResults;
        _logger = logger ?? NullLogger.Instance;
        _compactAsync = (strategy, messages, log, ct) =>
            CompactionProvider.CompactAsync(strategy, messages, log, ct);
    }

    /// <summary>
    /// Shortens the messages until they fit the token budget, or returns them unchanged when they already fit. If the compaction
    /// library throws, the classic fitter does the work instead.
    /// </summary>
    public async ValueTask<IReadOnlyList<ChatMessage>> FitAsync(
        IReadOnlyList<ChatMessage> messages,
        ChatOptions? options,
        int budgetTokens,
        double scale,
        CancellationToken cancellationToken)
    {
        // If the conversation fits, return it unchanged.
        int full = (int)(ContextSizeChatClient.EstimateTokens(messages, options) * scale);
        if (full <= budgetTokens)
        {
            return messages;
        }

        try
        {
            FitSetup setup = PrepareFit(messages, options, new FitBudget(budgetTokens, scale), full, cancellationToken);
            List<ChatMessage> result = await ShortenToRoomAsync(setup);

            // Return the same instance if nothing was removed.
            if (result.Count == messages.Count && result.SequenceEqual(messages))
            {
                return messages;
            }

            return result;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException))
        {
            return await FallBackToClassicAsync(ex, messages, options, new FitBudget(budgetTokens, scale), cancellationToken);
        }
    }

    /// <summary>
    /// Work out what the shortening steps need: the pinned head, the messages that may be shortened, the closing note, the
    /// two compaction triggers and the answer room the result must leave.
    /// </summary>
    private static FitSetup PrepareFit(
        IReadOnlyList<ChatMessage> request,
        ChatOptions? options,
        FitBudget budget,
        int full,
        CancellationToken cancellationToken)
    {
        int budgetTokens = budget.BudgetTokens;
        double scale = budget.Scale;

        // The fleet's closing note is not a turn of the conversation. Counted as one, it was the newest turn that is kept whole,
        // and the result the model had just asked for was left out.
        List<ChatMessage> note = [.. request.TakeLast(1).Where(ContextInjection.IsTail)];
        List<ChatMessage> messages = [.. request.SkipLast(note.Count)];
        int headCount = CountHeadMessages(messages);
        List<ChatMessage> head = [.. messages.Take(headCount)];

        // The newest check follow-up of a plan step says what is still failing and nothing newer replaces it, so it is
        // kept out of the shortening, as the classic policy keeps it, and put back where it was.
        int latest = FindLatestCheckFollowUp(messages, headCount);

        IEnumerable<ChatMessage> body = messages.Skip(headCount).Where((_, i) => i + headCount != latest);
        List<ChatMessage> pinned = latest < 0 ? [.. head, .. note] : [.. head, messages[latest], .. note];

        // Quantized target: compute once, used by both triggers.
        double quantum = budgetTokens * 0.25;
        double mustDrop = Math.Ceiling(Math.Max(full - budgetTokens, 1) / quantum) * quantum;

        // Triggers that work with the FLEET's token estimate.
        CompactionTrigger over = index => EstimateWithHead(pinned, index.GetIncludedMessages(), options, scale) > budgetTokens;
        CompactionTrigger enough = index =>
            full - EstimateWithHead(pinned, index.GetIncludedMessages(), options, scale) >= mustDrop;

        // The newest three groups are left whole while the answer keeps at least half its room. When they take more than
        // that (whole files read in one turn after another), two are kept, then only the newest one, which the model is
        // acting on. Not sooner: with one file kept, a model reading two read them in turn until its reads were spent.
        int most = budgetTokens + ContextSizeChatClient.MaxAnswerTokens / 2;

        return new FitSetup(messages, options, scale, headCount, head, body, latest, note, over, enough, most, cancellationToken);
    }

    /// <summary>
    /// Count the messages pinned at the front: everything up to and including the first user message (the task),
    /// or only the leading system messages when there is no user message.
    /// </summary>
    private static int CountHeadMessages(IReadOnlyList<ChatMessage> messages)
    {
        // Pin the head: all messages up to and including the first User message (the task).
        // If there is no User message, the head is only the leading System messages.
        int headCount = 0;
        int firstUser = -1;
        for (int i = 0; i < messages.Count; i++)
        {
            if (messages[i].Role == ChatRole.User)
            {
                firstUser = i;
                break;
            }
        }

        if (firstUser >= 0)
        {
            headCount = firstUser + 1;
        }
        else
        {
            for (int i = 0; i < messages.Count; i++)
            {
                if (messages[i].Role != ChatRole.System)
                    break;
                headCount = i + 1;
            }
        }

        return headCount;
    }

    /// <summary>Index of the newest check follow-up after the head, or -1 when there is none.</summary>
    private static int FindLatestCheckFollowUp(IReadOnlyList<ChatMessage> messages, int headCount)
    {
        for (int i = messages.Count - 1; i >= headCount; i--)
        {
            if (messages[i].Role == ChatRole.User && PlanMarker.FindMarkerId(messages[i].Text) is not null)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Shorten with the largest number of whole newest groups that leaves the answer its room: three, then two,
    /// then one.
    /// </summary>
    private async Task<List<ChatMessage>> ShortenToRoomAsync(FitSetup setup)
    {
        List<ChatMessage> result = await ShortenAsync(setup, preserved: 3);
        for (int preserved = 2; preserved >= 1 && EstimateWithHead(result, [], setup.Options, setup.Scale) > setup.Most; preserved--)
        {
            result = await ShortenAsync(setup, preserved);
        }

        return result;
    }

    /// <summary>Run one compaction pass over the shortenable messages and put the head, the newest check follow-up and the closing note back.</summary>
    private async Task<List<ChatMessage>> ShortenAsync(FitSetup setup, int preserved)
    {
        CompactionStrategy strategy = BuildStrategy(setup, preserved);

        var compact = CompactAsyncOverride ?? _compactAsync;
        IEnumerable<ChatMessage> compactedBody = await compact(strategy, setup.Body, _logger, setup.CancellationToken);

        // Merge collapsed messages (maf-collapse only)
        if (_collapseToolResults)
        {
            compactedBody = CollapsedToolCalls.Merge(compactedBody);
        }

        List<ChatMessage> shortened = [.. setup.Head, .. compactedBody];
        if (setup.Latest >= 0)
        {
            ReinsertLatestCheckFollowUp(shortened, setup);
        }

        shortened.AddRange(setup.Note);
        return shortened;
    }

    private CompactionStrategy BuildStrategy(FitSetup setup, int preserved)
    {
        CompactionStrategy strategy = _collapseToolResults
            ? new PipelineCompactionStrategy(
                new ToolResultCompactionStrategy(setup.Over, minimumPreservedGroups: preserved, target: setup.Enough)
                {
                    ToolCallFormatter = CollapsedToolCalls.Format
                },
                new TruncationCompactionStrategy(setup.Over, minimumPreservedGroups: preserved, target: setup.Enough))
            : new TruncationCompactionStrategy(setup.Over, minimumPreservedGroups: preserved, target: setup.Enough);
        return strategy;
    }

    private static void ReinsertLatestCheckFollowUp(List<ChatMessage> shortened, FitSetup setup)
    {
        // Before the first turn that came after it and is still whole; at the end when none is.
        var later = new HashSet<ChatMessage>(setup.Messages.Skip(setup.Latest + 1), ReferenceEqualityComparer.Instance);
        int at = shortened.FindIndex(setup.HeadCount, later.Contains);
        shortened.Insert(at < 0 ? shortened.Count : at, setup.Messages[setup.Latest]);
    }

    /// <summary>MAF threw: count the failure, log the first one once, and return the classic policy's result.</summary>
    private async ValueTask<IReadOnlyList<ChatMessage>> FallBackToClassicAsync(
        Exception ex,
        IReadOnlyList<ChatMessage> messages,
        ChatOptions? options,
        FitBudget budget,
        CancellationToken cancellationToken)
    {
        // MAF is experimental; if it throws, fall back to classic.
        Interlocked.Increment(ref _fallbackCount);
        if (Interlocked.CompareExchange(ref _fallbackLogged, 1, 0) == 0)
        {
            _logger.LogWarning(ex, "MAF compaction failed; falling back to classic policy.");
        }

        return await ClassicContextWindowFitter.Instance.FitAsync(messages, options, budget.BudgetTokens, budget.Scale, cancellationToken);
    }

    /// <summary>
    /// Everything FitAsync shares with its shortening steps. Private: it only carries values between the steps.
    /// </summary>
    private sealed record FitSetup(
        IReadOnlyList<ChatMessage> Messages,
        ChatOptions? Options,
        double Scale,
        int HeadCount,
        List<ChatMessage> Head,
        IEnumerable<ChatMessage> Body,
        int Latest,
        List<ChatMessage> Note,
        CompactionTrigger Over,
        CompactionTrigger Enough,
        int Most,
        CancellationToken CancellationToken);

    /// <summary>Estimate tokens for head + included messages.</summary>
    private static int EstimateWithHead(List<ChatMessage> head, IEnumerable<ChatMessage> included, ChatOptions? options, double scale)
    {
        var toEstimate = head.Concat(included).ToList();
        return (int)(ContextSizeChatClient.EstimateTokens(toEstimate, options) * scale);
    }
}
