using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Gives a plan round's log line what an OpenAI-compatible engine can tell about each model call. Ollama's own replies carry their
/// timings (see OllamaTimings); an engine like Junie Local reports token counts only: the tokens in the prompt, the tokens in the
/// answer and how many prompt tokens it already had in its cache. This client adds the two times it can measure from outside: the
/// time to the first word (which includes any wait for the model to load and for another request to finish) and the whole call.
/// A round whose model only calls tools has no words to wait for: its first word is the first tool call, which the client library
/// hands over when the answer has ended, so the two times come out nearly the same.
/// It also tells the round how its prompts started (see PrefixSample), as the Ollama client does.
/// Only the calls of a plan round are recorded (the router carries the round beside the request); any other call passes through unchanged.
/// A reply with no token counts leaves nothing behind, so the round's log line is not written for it.
/// </summary>
/// <param name="innerClient">The client that talks to the engine.</param>
/// <param name="time">The clock the calls are timed on; not set: the system clock.</param>
internal sealed class EngineCallTimingChatClient(IChatClient innerClient, TimeProvider? time = null) : DelegatingChatClient(innerClient)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc/>
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> sent = Materialize(messages);
        StepToolActivity? round = Begin(sent, options);
        long started = _time.GetTimestamp();

        ChatResponse response = await base.GetResponseAsync(sent, options, cancellationToken);

        // A whole reply has no first word to time: the split stays unreported and only the whole call is timed.
        if (round is not null && response.Usage is { } usage && Reported(usage))
        {
            round.RecordModelCall(Timing(usage, 0, 0, _time.GetElapsedTime(started).TotalSeconds));
        }

        return response;
    }

    /// <inheritdoc/>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> sent = Materialize(messages);
        StepToolActivity? round = Begin(sent, options);
        long started = _time.GetTimestamp();
        double? firstWordSeconds = null;
        UsageDetails? usage = null;

        await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(sent, options, cancellationToken).WithCancellation(cancellationToken))
        {
            if (firstWordSeconds is null && CarriesWords(update))
            {
                firstWordSeconds = _time.GetElapsedTime(started).TotalSeconds;
            }

            foreach (AIContent content in update.Contents)
            {
                if (content is UsageContent { Details: { } details })
                {
                    usage = details;
                }
            }

            yield return update;
        }

        // Only an answer that was read to its end is recorded: one that failed or was dropped half way has no token counts to trust.
        if (round is not null && usage is { } reported && Reported(reported))
        {
            double total = _time.GetElapsedTime(started).TotalSeconds;
            double firstWord = Math.Min(firstWordSeconds ?? total, total);
            round.RecordModelCall(Timing(reported, firstWord, total - firstWord, total));
        }
    }

    // The round the router carried for this call, told how the prompt starts; null for a call that is not from the plan runner.
    private static StepToolActivity? Begin(IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        if (RunnerCallContext.CurrentTelemetry is not { Round: { } round, Injection: var injection })
        {
            return null;
        }

        round.RecordPrefix(PrefixSample.Of(messages, options, injection));
        return round;
    }

    private static IReadOnlyList<ChatMessage> Materialize(IEnumerable<ChatMessage> messages) =>
        messages as IReadOnlyList<ChatMessage> ?? [.. messages];

    private static bool Reported(UsageDetails usage) => usage.InputTokenCount is not null || usage.OutputTokenCount is not null;

    // The first word is the first piece of text, of reasoning or of a tool call. An update that only opens the answer, or only carries
    // the token counts, is not one.
    private static bool CarriesWords(ChatResponseUpdate update) =>
        update.Contents.Any(content => content is TextContent { Text.Length: > 0 } or TextReasoningContent { Text.Length: > 0 } or FunctionCallContent);

    // The engine's token counts with the times measured here: the wait for the first word is counted as reading the prompt (it includes
    // a model load and a queue), the rest of the call as writing the answer. No load time is split out: the engine does not say it.
    private static OllamaCallTiming Timing(UsageDetails usage, double promptSeconds, double answerSeconds, double totalSeconds) =>
        new(usage.InputTokenCount ?? 0, promptSeconds, usage.OutputTokenCount ?? 0, answerSeconds, 0, totalSeconds, usage.CachedInputTokenCount ?? 0);
}
