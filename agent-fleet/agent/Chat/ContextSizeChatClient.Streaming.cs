using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Streaming a reply: opening the stream, retrying with a smaller window when Ollama refuses, and recording the outcome.
/// </summary>
internal sealed partial class ContextSizeChatClient
{
    /// <summary>Streams a reply update by update. A refused prompt is retried with a smaller window before anything is passed on.</summary>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> list = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
        Sized prepared = await PrepareAsync(list, options, cancellationToken);
        UsageDetails? usage = null;

        // Read by hand rather than with await foreach: a failure must be reported before it leaves the iterator, and a yield
        // cannot sit inside a try block that catches.
        (IAsyncEnumerator<ChatResponseUpdate> opened, Attempt attempt, Sized sized, bool more) = await OpenStreamAsync(prepared, cancellationToken);
        await using IAsyncEnumerator<ChatResponseUpdate> updates = opened;
        while (more)
        {
            usage = updates.Current.Contents.OfType<UsageContent>().LastOrDefault()?.Details ?? usage;
            yield return updates.Current;
            more = await NextUpdateAsync(updates, attempt, cancellationToken);
        }

        ReportSuccess(attempt);

        // Too late to ask again (the answer is already on its way), but the next request gets the bigger window.
        Observe(sized, usage);
    }

    // Starts the stream and reads up to its first update, which is where a refusal shows: nothing has been passed on yet, so a
    // smaller request can still take its place.
    private async Task<(IAsyncEnumerator<ChatResponseUpdate> Updates, Attempt Attempt, Sized Sent, bool More)> OpenStreamAsync(
        Sized sized, CancellationToken cancellationToken)
    {
        for (int refusals = 1; ; refusals++)
        {
            Attempt attempt = StartAttempt(sized);
            IAsyncEnumerator<ChatResponseUpdate>? updates = null;
            try
            {
                updates = StartStream(attempt, cancellationToken);
                bool more = await NextUpdateAsync(updates, attempt, cancellationToken);
                return (updates, attempt, sized, more);
            }
            catch (Exception exception)
            {
                if (updates is not null)
                {
                    await updates.DisposeAsync();
                }

                if (refusals > MaxRefusals || !IsPromptRefused(exception) ||
                    await SmallerAsync(sized, exception, cancellationToken) is not { } smaller)
                {
                    throw;
                }

                sized = smaller;
            }
        }
    }

    /// <summary>The options a request would be sent with, including the window size it asks for, without sending anything.</summary>
    internal async Task<ChatOptions> WithContextAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken) =>
        (await PrepareAsync(messages, options, cancellationToken)).Options;

    /// <summary>
    /// Learns from the prompt size Ollama reports. True when the prompt left less than the room kept for an answer, so the same
    /// request is worth asking again if a bigger window can be had.
    /// </summary>
    internal bool Observe(Sized sized, UsageDetails? usage)
    {
        if (!sized.Chosen || usage?.InputTokenCount is not long actual || actual <= 0 || sized.Estimate <= 0)
        {
            return false;
        }

        // The server is asked to refuse rather than cut, so a count is the whole prompt. One that ends this close to the window is
        // taken as the window at least, in case a server cuts all the same.
        bool full = actual >= sized.Size - FullMargin;
        if (full || sized.Estimate >= SmallestLesson)
        {
            Learn((double)(full ? Math.Max(actual, sized.Size) : actual) / sized.Estimate);
        }

        if (full)
        {
            logger.LogWarning(
                "A prompt to {Model} used {Actual} of its {Size} tokens of context, leaving little room for the answer. Estimates for " +
                "this machine are now scaled by {Scale:0.00}.", model, actual, sized.Size, Scale);
        }

        return full;
    }

    // Remembers one count against its estimate and works the scale out again.
    private void Learn(double ratio)
    {
        lock (_gate)
        {
            _counts.Enqueue(ratio);
            if (_counts.Count > RememberedCounts)
            {
                _counts.Dequeue();
            }

            _scale = Math.Clamp(_counts.Max() * CountMargin, LeastScale, MostScale);
        }
    }

    private IAsyncEnumerator<ChatResponseUpdate> StartStream(Attempt attempt, CancellationToken cancellationToken)
    {
        SetTelemetryTags(attempt);
        try
        {
            return base.GetStreamingResponseAsync(attempt.Prepared.Messages, attempt.Prepared.Options, cancellationToken).GetAsyncEnumerator();
        }
        catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken))
        {
            Activity.Current?.SetTag("fleet.http_status", StatusOf(exception));
            Activity.Current?.SetStatus(ActivityStatusCode.Error);
            ReportFailure(attempt, exception);
            throw;
        }
    }

    private async ValueTask<bool> NextUpdateAsync(IAsyncEnumerator<ChatResponseUpdate> updates, Attempt attempt, CancellationToken cancellationToken)
    {
        try
        {
            return await updates.MoveNextAsync();
        }
        catch (Exception exception) when (!IsCallerCancellation(exception, cancellationToken))
        {
            Activity.Current?.SetTag("fleet.http_status", StatusOf(exception));
            Activity.Current?.SetStatus(ActivityStatusCode.Error);
            ReportFailure(attempt, exception);
            throw;
        }
    }

    // Records the request as the last one sent. The shared start is what tells a request that changed the start of the
    // conversation (after a shortening, or a new message in front) from one that only added to its end.
    private Attempt StartAttempt(Sized sized)
    {
        // The request as it leaves for the server, so the log line of a plan round can say how alike the starts of its prompts were.
        if (RunnerCallContext.CurrentTelemetry is { Round: { } round, Injection: var injection })
        {
            round.RecordPrefix(PrefixSample.Of(sized.Messages, sized.Options, injection));
        }

        int[] fingerprints = new int[sized.Messages.Count];
        for (int index = 0; index < fingerprints.Length; index++)
        {
            fingerprints[index] = Fingerprint(sized.Messages[index]);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        SentRequest? last;
        lock (_gate)
        {
            last = _lastSent;
            _lastSent = new SentRequest(fingerprints, sized.Estimate, sized.Size, now);
        }

        if (last is null)
        {
            return new Attempt(sized, 0, "first request on this client", Stopwatch.StartNew());
        }

        int shared = 0;
        int comparable = Math.Min(last.Fingerprints.Length, fingerprints.Length);
        while (shared < comparable && last.Fingerprints[shared] == fingerprints[shared])
        {
            shared++;
        }

        string previous = FormattableString.Invariant($"previous request {(now - last.SentAt).TotalSeconds:0.0} s earlier with num_ctx {last.Size} and about {last.Estimate} tokens");
        return new Attempt(sized, shared, previous, Stopwatch.StartNew());
    }

    private void ReportFailure(Attempt attempt, Exception exception)
    {
        string error = exception.Message.ReplaceLineEndings(" ");
        logger.LogWarning(
            "A request to {Model} failed after {ElapsedMs} ms with HTTP status {Status}: shared prefix {SharedPrefix} of {MessageCount} messages, " +
            "about {Tokens} tokens, num_ctx {NumCtx}, {ToolCount} tools, followed a shortening {Shortened}, {Previous}. {ErrorType}: {Error}",
            model, attempt.Clock.ElapsedMilliseconds, StatusOf(exception), attempt.SharedPrefix, attempt.Prepared.Messages.Count,
            attempt.Prepared.Estimate, attempt.Prepared.Size, attempt.Prepared.Options.Tools?.Count ?? 0, attempt.Prepared.FollowedShortening,
            attempt.Previous, exception.GetType().Name, error[..Math.Min(200, error.Length)]);
    }

    private void ReportSuccess(Attempt attempt)
    {
        if (!attempt.Prepared.FollowedShortening)
        {
            return;
        }

        logger.LogInformation(
            "A request to {Model} succeeded after {ElapsedMs} ms with HTTP status ok: shared prefix {SharedPrefix} of {MessageCount} messages, " +
            "about {Tokens} tokens, num_ctx {NumCtx}, {ToolCount} tools, followed a shortening {Shortened}, {Previous}.",
            model, attempt.Clock.ElapsedMilliseconds, attempt.SharedPrefix, attempt.Prepared.Messages.Count, attempt.Prepared.Estimate,
            attempt.Prepared.Size, attempt.Prepared.Options.Tools?.Count ?? 0, attempt.Prepared.FollowedShortening, attempt.Previous);
    }

    // A caller that stops its own request is not a failure of the model's server; a timeout of the HTTP client is.
    private static bool IsCallerCancellation(Exception exception, CancellationToken cancellationToken) =>
        exception is OperationCanceledException && cancellationToken.IsCancellationRequested;
}
