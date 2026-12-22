using System.Net;
using System.Text.Json;

namespace AgentFleet.Tests;

/// <summary>
/// A stand-in for Junie Local's gateway as the fleet meets it. It answers the model list with one model named by its id, answers
/// /v1/status with the document the test gives (or with 404, as a version that has none does), and answers a chat request with the
/// function the test gives. With <see cref="Lifecycle"/> it behaves like the real one: the first request after an unload loads the
/// model while it holds the gateway's lifecycle (the test ends the load when it likes), and a request that arrives meanwhile is
/// turned away at once with 503 and no Retry-After. A key is required when the test names one.
/// </summary>
internal sealed class FakeJunieGateway : HttpMessageHandler
{
    /// <summary>The id the gateway lists its one model under.</summary>
    public const string Model = "local-model-a";

    /// <summary>Where the gateway is, as a machine's address in the config.</summary>
    public const string Address = "http://worker-a.example.test:19239/v1";

    /// <summary>The key a test gives the fleet and requires of the gateway.</summary>
    public const string Key = "test-key-1";

    /// <summary>A chat answer that has a message.</summary>
    public const string Completion = "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}";

    private const string ModelList = "{\"object\":\"list\",\"data\":[{\"id\":\"local-model-a\",\"object\":\"model\",\"owned_by\":\"local\"}]}";

    private readonly object _gate = new();
    private readonly List<string> _questionHosts = [];
    private bool _loading;

    /// <summary>The key a request must carry, or null to take any.</summary>
    public string? RequiredKey { get; init; }

    /// <summary>True to behave as the real gateway does with its model loaded, loading and unloaded (see the type's summary).</summary>
    public bool Lifecycle { get; init; }

    /// <summary>The document /v1/status answers with; null answers 404. With <see cref="Lifecycle"/> it is read from the lifecycle when null.</summary>
    public string? Status { get; set; }

    /// <summary>How a chat request is answered when the lifecycle does not: its number (1 for the first) and the request. A completion by default.</summary>
    public Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? OnChat { get; set; }

    /// <summary>Whether the model is loaded (the lifecycle's state; a test sets it to start loaded).</summary>
    public bool Loaded { get; set; }

    /// <summary>How many times the lifecycle started to load the model.</summary>
    public int Loads { get; private set; }

    /// <summary>Completes when the lifecycle starts loading the model.</summary>
    public TaskCompletionSource LoadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The test completes it to end the load the lifecycle started.</summary>
    public TaskCompletionSource LoadFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the model is loaded and the gateway takes requests again, which comes just after the test ends the load.</summary>
    public TaskCompletionSource LoadSettled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Every request in arrival order: its path, the Authorization header it carried and its body.</summary>
    public List<(string Path, string? Authorization, string Body)> Seen { get; } = [];

    /// <summary>The document /v1/status answers with for each host, when a test serves several machines through this one handler; null for a host answers 404.</summary>
    public Func<string, string?>? StatusByHost { get; set; }

    /// <summary>The host of every chat request in arrival order, for a test that serves several machines through this one handler.</summary>
    public IReadOnlyList<string> QuestionHosts
    {
        get
        {
            lock (_gate)
            {
                return [.. _questionHosts];
            }
        }
    }

    /// <summary>The path of every request in arrival order.</summary>
    public IReadOnlyList<string> Paths
    {
        get
        {
            lock (_gate)
            {
                return [.. Seen.Select(seen => seen.Path)];
            }
        }
    }

    /// <summary>The body of every chat request in arrival order.</summary>
    public IReadOnlyList<string> Questions
    {
        get
        {
            lock (_gate)
            {
                return [.. Seen.Where(seen => seen.Path.EndsWith("/chat/completions", StringComparison.Ordinal)).Select(seen => seen.Body)];
            }
        }
    }

    /// <summary>A status document, with the fields the real one has. Free text goes in the detail and the error fields, as the real one's does.</summary>
    /// <param name="loaded">Whether the model is loaded.</param>
    /// <param name="phase">The top-level phase word.</param>
    /// <param name="windowsStatus">The status word of the engine's own block.</param>
    /// <param name="inProgress">Whether a request is being answered.</param>
    /// <param name="inFlight">How many requests are in flight: those running and those waiting.</param>
    /// <param name="queueDepth">How many requests wait behind the running one.</param>
    /// <param name="detail">Free text the engine writes about its phase.</param>
    /// <param name="warmupError">Free text the engine writes about a failed cache warm-up.</param>
    public static string StatusJson(bool loaded, string phase = "ready", string windowsStatus = "unloaded", bool inProgress = false,
        int inFlight = 0, int queueDepth = 0, string? detail = null, string? warmupError = null) =>
        JsonSerializer.Serialize(new
        {
            phase,
            phase_detail = detail,
            model = new { loaded, id = Model, context_limit = 500000 },
            memory = new { gpu = new { totalMiB = 16376, usedMiB = 1800, freeMiB = 14249 } },
            inference = new { in_progress = inProgress, in_flight = inFlight, queue_depth = queueDepth },
            extra = new { windows = new { status = windowsStatus, phase = windowsStatus, retryAfterSeconds = 0, modelLoaded = loaded, cacheWarmupError = warmupError } }
        });

    /// <summary>The status of a model that is not loaded.</summary>
    public static string Unloaded => StatusJson(loaded: false);

    /// <summary>The status of a model that is being loaded.</summary>
    public static string Loading => StatusJson(loaded: false, phase: "loading_model", windowsStatus: "loading_model");

    /// <summary>The status of a model that is loaded and has nothing to do.</summary>
    public static string Idle => StatusJson(loaded: true, windowsStatus: "ready");

    /// <summary>The status of a model that is loaded and answering a request, with others waiting behind it.</summary>
    /// <param name="waiting">How many requests wait.</param>
    public static string Busy(int waiting = 0) =>
        StatusJson(loaded: true, windowsStatus: "ready", inProgress: true, inFlight: 1 + waiting, queueDepth: waiting);

    /// <summary>The answer a gateway gives a request that arrives while it loads its model: 503 at once, and no Retry-After unless one is given.</summary>
    /// <param name="retryAfter">The Retry-After header's value, or null for none.</param>
    /// <param name="status">The status; 503 by default.</param>
    /// <param name="body">The answer's body.</param>
    public static HttpResponseMessage TurnedAway(string? retryAfter = null, HttpStatusCode status = HttpStatusCode.ServiceUnavailable,
        string body = "{\"detail\":\"Runner lifecycle operation in progress\"}")
    {
        HttpResponseMessage reply = TestDoubles.JsonReply(body, status);
        if (retryAfter is not null)
        {
            reply.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        }

        return reply;
    }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        string path = request.RequestUri!.AbsolutePath;
        string? authorization = request.Headers.Authorization?.ToString();
        int number;
        lock (_gate)
        {
            Seen.Add((path, authorization, body));
            number = Seen.Count(seen => seen.Path.EndsWith("/chat/completions", StringComparison.Ordinal));
            if (path.EndsWith("/chat/completions", StringComparison.Ordinal))
            {
                _questionHosts.Add(request.RequestUri.Host);
            }
        }

        if (RequiredKey is not null && authorization != $"Bearer {RequiredKey}")
        {
            return TestDoubles.JsonReply("{\"detail\":\"Invalid API key\"}", HttpStatusCode.Unauthorized);
        }

        if (path.EndsWith("/models", StringComparison.Ordinal))
        {
            return TestDoubles.JsonReply(ModelList);
        }

        if (path.EndsWith("/status", StringComparison.Ordinal))
        {
            return (StatusByHost is null ? CurrentStatus() : StatusByHost(request.RequestUri.Host)) is { } status
                ? TestDoubles.JsonReply(status)
                : TestDoubles.JsonReply("{\"detail\":\"Not Found\"}", HttpStatusCode.NotFound);
        }

        if (path.EndsWith("/chat/completions", StringComparison.Ordinal))
        {
            if (Lifecycle)
            {
                return await LifecycleChatAsync(cancellationToken);
            }

            return OnChat is null ? TestDoubles.JsonReply(Completion) : await OnChat(number, request, cancellationToken);
        }

        return TestDoubles.JsonReply("{}");
    }

    private string? CurrentStatus()
    {
        if (Status is not null || !Lifecycle)
        {
            return Status;
        }

        lock (_gate)
        {
            return _loading ? Loading : Loaded ? Idle : Unloaded;
        }
    }

    // The first request after an unload loads the model, holding the lifecycle until the test ends the load; any other request that
    // arrives meanwhile is turned away at once.
    private async Task<HttpResponseMessage> LifecycleChatAsync(CancellationToken cancellationToken)
    {
        bool startsLoad;
        lock (_gate)
        {
            if (_loading)
            {
                return TurnedAway();
            }

            startsLoad = !Loaded;
            if (startsLoad)
            {
                _loading = true;
                Loads++;
            }
        }

        if (startsLoad)
        {
            LoadStarted.TrySetResult();
            await LoadFinished.Task.WaitAsync(cancellationToken);
            lock (_gate)
            {
                Loaded = true;
                _loading = false;
            }

            LoadSettled.TrySetResult();
        }

        return TestDoubles.JsonReply(Completion);
    }
}
