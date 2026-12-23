using System.ClientModel.Primitives;
using System.Runtime.CompilerServices;

namespace AgentFleet;

/// <summary>
/// When a request to a Junie Local or Strata server is sent again. The server loads its model on the first request after it has unloaded it,
/// which takes tens of seconds, and turns every other request that arrives meanwhile away at once with 503 (also while it unloads
/// or applies a setting). The SDK's own policy gives up after about three tries, a few seconds, so a request that met the load
/// failed. This policy waits for it instead:
/// 503 and 429 are sent again, every few seconds, for as long as the request has waited less than <see cref="LoadWaitBudget"/>;
/// 500, 502, 504 and a broken connection are sent again once, and only when that try failed within <see cref="QuickFailure"/>, so a
/// request that ran a long time and then failed is never sent twice; a cancelled request and every other answer (401, 403, 404,
/// 400, 408 and the other 4xx) are never sent again. The wait before a new try is the answer's Retry-After header, kept between
/// one and fifteen seconds, or three seconds (two for a failure). Nothing of an answer's body is read, kept or logged: it is the
/// engine's own text, and a retry is logged with its status number and the wait only.
/// </summary>
internal sealed class JunieRetryPolicy : ClientRetryPolicy
{
    /// <summary>How long a request that is turned away with 503 or 429 waits in all: a new try starts only while it has waited this long or less.</summary>
    internal static readonly TimeSpan LoadWaitBudget = TimeSpan.FromSeconds(180);

    /// <summary>A try that failed with 500, 502, 504 or a broken connection is sent once more only if it took less time than this.</summary>
    internal static readonly TimeSpan QuickFailure = TimeSpan.FromSeconds(30);

    // The wait before a new try when the answer names none, and the least and most it may name.
    private static readonly TimeSpan LoadDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan FailureDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShortestDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestDelay = TimeSpan.FromSeconds(15);

    // The wait decides how long a request is tried, not the count: far more tries than the budget allows at the shortest wait (180).
    private const int MostTries = 200;

    private readonly ILogger _logger;
    private readonly string _engine;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly TimeProvider _time;
    private readonly ConditionalWeakTable<PipelineMessage, Attempt> _attempts = new();

    /// <summary>Creates the policy. The wait and the clock are those of the system unless a test gives its own, so that no test sleeps.</summary>
    /// <param name="logger">Where each new try is logged, with the answer's status and the wait.</param>
    /// <param name="wait">Waits the given time before a new try; Task.Delay when null.</param>
    /// <param name="time">The clock the budget is counted on; the system clock when null.</param>
    /// <param name="engine">The engine's name in the log.</param>
    public JunieRetryPolicy(ILogger logger, Func<TimeSpan, CancellationToken, Task>? wait = null, TimeProvider? time = null, string engine = "Junie Local")
        : base(MostTries)
    {
        _logger = logger;
        _engine = engine;
        _time = time ?? TimeProvider.System;
        _wait = wait ?? ((delay, cancellationToken) => Task.Delay(delay, _time, cancellationToken));
    }

    /// <inheritdoc/>
    protected override void OnSendingRequest(PipelineMessage message)
    {
        NoteSending(message);
        base.OnSendingRequest(message);
    }

    /// <inheritdoc/>
    protected override ValueTask OnSendingRequestAsync(PipelineMessage message)
    {
        NoteSending(message);
        return base.OnSendingRequestAsync(message);
    }

    /// <inheritdoc/>
    protected override bool ShouldRetry(PipelineMessage message, Exception? exception) => Decide(message, exception);

    /// <inheritdoc/>
    protected override ValueTask<bool> ShouldRetryAsync(PipelineMessage message, Exception? exception) => new(Decide(message, exception));

    /// <inheritdoc/>
    protected override TimeSpan GetNextDelay(PipelineMessage message, int tryCount)
    {
        if (!_attempts.TryGetValue(message, out Attempt? attempt))
        {
            return LoadDelay;
        }

        if (attempt.Status is { } status)
        {
            _logger.LogInformation("{Engine} answered {Status}; the request is sent again in {DelaySeconds} s.", _engine, status, attempt.Delay.TotalSeconds);
        }
        else
        {
            _logger.LogInformation("The connection to {Engine} failed; the request is sent again in {DelaySeconds} s.", _engine, attempt.Delay.TotalSeconds);
        }

        return attempt.Delay;
    }

    /// <inheritdoc/>
    protected override Task WaitAsync(TimeSpan time, CancellationToken cancellationToken) => _wait(time, cancellationToken);

    /// <inheritdoc/>
    protected override void Wait(TimeSpan time, CancellationToken cancellationToken) => _wait(time, cancellationToken).GetAwaiter().GetResult();

    // What one request has been through: when it was first sent, when this try started, whether its one quick retry is spent, and what
    // the decision to send it again says (the answer's status, none for a broken connection, and the wait).
    private sealed class Attempt(DateTimeOffset firstSentUtc)
    {
        public DateTimeOffset FirstSentUtc { get; } = firstSentUtc;

        public DateTimeOffset TryStartedUtc { get; set; } = firstSentUtc;

        public bool QuickRetryUsed { get; set; }

        public int? Status { get; set; }

        public TimeSpan Delay { get; set; } = LoadDelay;
    }

    private void NoteSending(PipelineMessage message)
    {
        DateTimeOffset now = _time.GetUtcNow();
        _attempts.GetValue(message, _ => new Attempt(now)).TryStartedUtc = now;
    }

    private bool Decide(PipelineMessage message, Exception? exception)
    {
        // The caller gave up, or this request never went through this policy: nothing is sent again.
        if (message.CancellationToken.IsCancellationRequested || !_attempts.TryGetValue(message, out Attempt? attempt))
        {
            return false;
        }

        DateTimeOffset now = _time.GetUtcNow();
        if (exception is not null)
        {
            return IsBrokenConnection(exception) && AllowQuickRetry(attempt, now, response: null);
        }

        return message.Response switch
        {
            { Status: 503 or 429 } turnedAway => AllowLoadWait(attempt, turnedAway, now),
            { Status: 500 or 502 or 504 } failed => AllowQuickRetry(attempt, now, failed),
            _ => false
        };
    }

    // A server that is loading or busy: sent again for as long as the wait and the next wait fit in the budget.
    private static bool AllowLoadWait(Attempt attempt, PipelineResponse response, DateTimeOffset now)
    {
        TimeSpan delay = DelayFor(response, LoadDelay, now);
        if (now - attempt.FirstSentUtc + delay > LoadWaitBudget)
        {
            return false;
        }

        attempt.Status = response.Status;
        attempt.Delay = delay;
        return true;
    }

    // A failure that may be a hiccup: sent again once, and only when it came quickly.
    private static bool AllowQuickRetry(Attempt attempt, DateTimeOffset now, PipelineResponse? response)
    {
        if (attempt.QuickRetryUsed || now - attempt.TryStartedUtc >= QuickFailure)
        {
            return false;
        }

        attempt.QuickRetryUsed = true;
        attempt.Status = response?.Status;
        attempt.Delay = response is null ? FailureDelay : DelayFor(response, FailureDelay, now);
        return true;
    }

    private static TimeSpan DelayFor(PipelineResponse response, TimeSpan fallback, DateTimeOffset now) =>
        RetryAfter.Delay(response.Headers.TryGetValue("Retry-After", out string? value) ? value : null, now, fallback, ShortestDelay, LongestDelay);

    // The connection to the server failed (refused, reset, cut off), not the caller's cancellation or a timeout.
    private static bool IsBrokenConnection(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is OperationCanceledException)
            {
                return false;
            }

            if (current is HttpRequestException or IOException)
            {
                return true;
            }
        }

        return false;
    }
}
