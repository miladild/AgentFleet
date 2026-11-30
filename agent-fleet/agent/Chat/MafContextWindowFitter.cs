#pragma warning disable MAAI001

using System.Text.Json;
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
    private const string EarlierToolCallPrefix = "[earlier tool call] ";
    private const string EarlierToolCallsHeader = "[earlier tool calls, shortened]";

    private int _fallbackCount = 0;
    private int _fallbackLogged = 0;
    private readonly bool _collapseToolResults;
    private readonly ILogger _logger;
    private readonly Func<CompactionStrategy, IEnumerable<ChatMessage>, ILogger, CancellationToken, Task<IEnumerable<ChatMessage>>> _compactAsync;

    public string Name => _collapseToolResults ? "maf-collapse" : "maf-truncate";

    /// <summary>Incremented when MAF throws and we fall back to the classic policy.</summary>
    internal int FallbackCount => _fallbackCount;

    /// <summary>
    /// For testing: inject a custom compaction function (defaults to CompactionProvider.CompactAsync).
    /// Allows tests to force failures to verify fallback behavior.
    /// </summary>
    public Func<CompactionStrategy, IEnumerable<ChatMessage>, ILogger, CancellationToken, Task<IEnumerable<ChatMessage>>>? CompactAsyncOverride { get; init; }

    public MafContextWindowFitter(
        bool collapseToolResults,
        ILogger? logger = null)
    {
        _collapseToolResults = collapseToolResults;
        _logger = logger ?? NullLogger.Instance;
        _compactAsync = (strategy, messages, log, ct) =>
            CompactionProvider.CompactAsync(strategy, messages, log, ct);
    }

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
            FitSetup setup = PrepareFit(messages, options, budgetTokens, scale, full, cancellationToken);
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
            return await FallBackToClassicAsync(ex, messages, options, budgetTokens, scale, cancellationToken);
        }
    }

    /// <summary>
    /// Work out what the shortening steps need: the pinned head, the messages that may be shortened, the two
    /// compaction triggers and the answer room the result must leave.
    /// </summary>
    private static FitSetup PrepareFit(
        IReadOnlyList<ChatMessage> messages,
        ChatOptions? options,
        int budgetTokens,
        double scale,
        int full,
        CancellationToken cancellationToken)
    {
        int headCount = CountHeadMessages(messages);
        List<ChatMessage> head = new(messages.Take(headCount));

        // The newest check follow-up of a plan step says what is still failing and nothing newer replaces it, so it is
        // kept out of the shortening, as the classic policy keeps it, and put back where it was.
        int latest = FindLatestCheckFollowUp(messages, headCount);

        IEnumerable<ChatMessage> body = messages.Skip(headCount).Where((_, i) => i + headCount != latest);
        List<ChatMessage> pinned = latest < 0 ? head : [.. head, messages[latest]];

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

        return new FitSetup(messages, options, scale, headCount, head, body, latest, over, enough, most, cancellationToken);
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
            // Count leading System messages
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
            if (messages[i].Role == ChatRole.User && FleetPlanStore.FindMarkerId(messages[i].Text) is not null)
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

    /// <summary>Run one compaction pass over the shortenable messages and put the head and the newest check follow-up back.</summary>
    private async Task<List<ChatMessage>> ShortenAsync(FitSetup setup, int preserved)
    {
        // Build and run the compaction strategy.
        CompactionStrategy strategy = BuildStrategy(setup, preserved);

        var compact = CompactAsyncOverride ?? _compactAsync;
        IEnumerable<ChatMessage> compactedBody = await compact(strategy, setup.Body, _logger, setup.CancellationToken);

        // Merge collapsed messages (maf-collapse only)
        if (_collapseToolResults)
        {
            compactedBody = MergeCollapsed(compactedBody);
        }

        List<ChatMessage> shortened = setup.Head.Concat(compactedBody).ToList();
        if (setup.Latest >= 0)
        {
            ReinsertLatestCheckFollowUp(shortened, setup);
        }

        return shortened;
    }

    private CompactionStrategy BuildStrategy(FitSetup setup, int preserved)
    {
        CompactionStrategy strategy = _collapseToolResults
            ? new PipelineCompactionStrategy(
                new ToolResultCompactionStrategy(setup.Over, minimumPreservedGroups: preserved, target: setup.Enough)
                {
                    ToolCallFormatter = FormatCollapsed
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
        int budgetTokens,
        double scale,
        CancellationToken cancellationToken)
    {
        // MAF is experimental; if it throws, fall back to classic.
        Interlocked.Increment(ref _fallbackCount);
        if (Interlocked.CompareExchange(ref _fallbackLogged, 1, 0) == 0)
        {
            _logger.LogWarning(ex, "MAF compaction failed; falling back to classic policy.");
        }

        return await ClassicContextWindowFitter.Instance.FitAsync(messages, options, budgetTokens, scale, cancellationToken);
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

    /// <summary>
    /// Format a collapsed tool call group as a single line with minimal detail.
    /// Each tool call is paired with its result: "name(args) -> result".
    /// Whitespace is flattened to single spaces before length cuts.
    /// Arguments are cut at 160 chars with "...", results at 200 chars.
    /// RemovedMarker is added at most once per group.
    /// Unpaired results are shown on their own.
    /// </summary>
    private static string FormatCollapsed(CompactionMessageGroup group)
    {
        Dictionary<string, string> results = CollectResults(group, out bool needsMarker);
        var lines = new List<string>();

        // Pair calls with results
        foreach (ChatMessage message in group.Messages)
        {
            foreach (var content in message.Contents.OfType<FunctionCallContent>())
            {
                lines.Add(FormatCall(content, results));
            }
        }

        AddUnpairedResults(group, results, lines);

        string content_str = EarlierToolCallPrefix + string.Join("; ", lines);
        if (needsMarker && !content_str.Contains(ContextSizeChatClient.RemovedMarker))
        {
            content_str += " " + ContextSizeChatClient.RemovedMarker;
        }
        return content_str;
    }

    /// <summary>Map each result's call ID to its flattened, cut text. Sets <paramref name="needsMarker"/> when one was cut.</summary>
    private static Dictionary<string, string> CollectResults(CompactionMessageGroup group, out bool needsMarker)
    {
        needsMarker = false;
        // Build a map of call IDs to their results for pairing
        var results = new Dictionary<string, string>();
        foreach (ChatMessage message in group.Messages)
        {
            foreach (var content in message.Contents.OfType<FunctionResultContent>())
            {
                string resultText = content.Result?.ToString() ?? "";
                // Flatten whitespace before applying length cut
                resultText = FlattenWhitespace(resultText);
                if (resultText.Length > 200)
                {
                    resultText = resultText[..200];
                    needsMarker = true;
                }
                results[content.CallId] = resultText;
            }
        }

        return results;
    }

    /// <summary>One call as "name(args)", with its result after " -> " when one was paired.</summary>
    private static string FormatCall(FunctionCallContent content, Dictionary<string, string> results)
    {
        string args = content.Arguments is not null
            ? JsonSerializer.Serialize(content.Arguments)
            : "";
        // Flatten whitespace before applying length cut
        args = FlattenWhitespace(args);

        if (args.Length > 160)
        {
            args = args[..160] + "...";
        }

        if (results.TryGetValue(content.CallId, out string? resultText))
        {
            return $"{content.Name}({args}) -> {resultText}";
        }

        return $"{content.Name}({args})";
    }

    /// <summary>Add the results whose call is not in the group, each on its own line.</summary>
    private static void AddUnpairedResults(CompactionMessageGroup group, Dictionary<string, string> results, List<string> lines)
    {
        var pairedIds = group.Messages
            .SelectMany(m => m.Contents.OfType<FunctionCallContent>())
            .Select(c => c.CallId)
            .ToHashSet();

        foreach (var result in results)
        {
            if (!pairedIds.Contains(result.Key))
            {
                lines.Add(result.Value);
            }
        }
    }

    /// <summary>
    /// Flatten every run of whitespace (spaces, tabs, CR, LF) to a single space.
    /// </summary>
    private static string FlattenWhitespace(string text)
    {
        return System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ");
    }

    /// <summary>
    /// Merge consecutive collapsed messages into one per run.
    /// A collapsed message is: role Assistant, one TextContent starting with EarlierToolCallPrefix.
    /// Merges into: EarlierToolCallsHeader + "\n1. line1\n2. line2\n..."
    /// </summary>
    private static List<ChatMessage> MergeCollapsed(IEnumerable<ChatMessage> messages)
    {
        var result = new List<ChatMessage>();
        var collapsedRun = new List<ChatMessage>();

        foreach (var msg in messages)
        {
            bool isCollapsed = msg.Role == ChatRole.Assistant &&
                msg.Contents.Count == 1 &&
                msg.Contents[0] is TextContent textContent &&
                textContent.Text.StartsWith(EarlierToolCallPrefix, StringComparison.Ordinal);

            if (isCollapsed)
            {
                collapsedRun.Add(msg);
            }
            else
            {
                // End of run - merge if there were any
                if (collapsedRun.Count > 0)
                {
                    result.Add(CreateMergedMessage(collapsedRun));
                    collapsedRun.Clear();
                }
                result.Add(msg);
            }
        }

        // Handle final run
        if (collapsedRun.Count > 0)
        {
            result.Add(CreateMergedMessage(collapsedRun));
        }

        return result;
    }

    private static ChatMessage CreateMergedMessage(List<ChatMessage> collapsed)
    {
        var lines = new List<string> { EarlierToolCallsHeader };
        int lineNum = 1;

        foreach (var msg in collapsed)
        {
            var textContent = (TextContent)msg.Contents[0];
            string originalText = textContent.Text;

            // Remove EarlierToolCallPrefix
            string withoutPrefix = originalText.StartsWith(EarlierToolCallPrefix, StringComparison.Ordinal)
                ? originalText[EarlierToolCallPrefix.Length..]
                : originalText;

            lines.Add($"{lineNum}. {withoutPrefix}");
            lineNum++;
        }

        string mergedText = string.Join("\n", lines);
        return new ChatMessage(ChatRole.Assistant, mergedText);
    }
}
