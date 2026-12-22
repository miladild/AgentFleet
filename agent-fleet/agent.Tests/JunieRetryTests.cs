using System.ClientModel;
using System.ClientModel.Primitives;
using System.Globalization;
using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// What the fleet does when Junie Local turns a request away. The gateway loads its model on the first request after an unload, which
/// takes tens of seconds, and answers every other request that arrives meanwhile with 503 at once. A request waits for that (up to three
/// minutes) instead of failing, a quick server error is tried once more, and a refused key, an unknown model or a cancelled request is
/// never sent again. The forced health question waits the same way inside its own limit. Nothing sleeps for real: the waits and the clock are the test's.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class JunieRetryTests : IDisposable
{
    private static readonly TimeSpan Three = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Two = TimeSpan.FromSeconds(2);

    private readonly ScratchFolder _directory = new("fleet-junie-retry-", ScratchTeardown.Tolerant);
    private readonly JunieEnvironment _environment = new();
    private readonly ManualClock _clock = new();
    private readonly RecordingLogger _retryLog = new();
    private readonly List<TimeSpan> _waits = [];

    public void Dispose()
    {
        _environment.Dispose();
        _directory.Dispose();
    }

    private static HttpResponseMessage Ok() => TestDoubles.JsonReply(FakeJunieGateway.Completion);

    // Answers chat request number n with the n-th reply (the last one for every later request).
    private static Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Replies(params Func<HttpResponseMessage>[] replies) =>
        (number, _, _) => Task.FromResult(replies[Math.Min(number, replies.Length) - 1]());

    // The policy's wait: it only notes the wait and moves the clock, so a test runs at once and the budget is counted on the clock.
    private Task Wait(TimeSpan delay, CancellationToken cancellationToken)
    {
        lock (_waits)
        {
            _waits.Add(delay);
        }

        _clock.Advance(delay);
        return Task.CompletedTask;
    }

    private IChatClient Client(FakeJunieGateway gateway, Func<TimeSpan, CancellationToken, Task>? wait = null) =>
        OllamaNodeClient.Create(
            new OllamaNodeConnection(new Uri(FakeJunieGateway.Address), FakeJunieGateway.Model, "junie", 32768, TimeSpan.FromSeconds(30),
                NodeThinking.Off, gateway, RetryPolicy: new JunieRetryPolicy(_retryLog, wait ?? Wait, _clock)),
            NullLogger.Instance);

    private static Task<ChatResponse> Ask(IChatClient client, CancellationToken cancellationToken = default) =>
        client.GetResponseAsync([new ChatMessage(ChatRole.User, "write the file")], cancellationToken: cancellationToken);

    // ---- which answers are sent again, and after how long ----

    [Fact]
    public async Task A_503_with_retry_after_is_sent_again_after_the_pause_it_asks_for()
    {
        var gateway = new FakeJunieGateway { OnChat = Replies(() => FakeJunieGateway.TurnedAway("7"), Ok) };

        ChatResponse response = await Ask(Client(gateway));

        Assert.Equal("OK", response.Text);
        Assert.Equal([TimeSpan.FromSeconds(7)], _waits);
        Assert.Equal(2, gateway.Questions.Count);
    }

    [Fact]
    public async Task A_503_without_retry_after_is_sent_again_after_three_seconds()
    {
        var gateway = new FakeJunieGateway { OnChat = Replies(() => FakeJunieGateway.TurnedAway(), Ok) };

        ChatResponse response = await Ask(Client(gateway));

        Assert.Equal("OK", response.Text);
        Assert.Equal([Three], _waits);
    }

    [Fact]
    public async Task A_429_is_sent_again_like_a_503()
    {
        var gateway = new FakeJunieGateway
        {
            OnChat = Replies(() => FakeJunieGateway.TurnedAway(status: HttpStatusCode.TooManyRequests), () => FakeJunieGateway.TurnedAway("5", HttpStatusCode.TooManyRequests), Ok)
        };

        ChatResponse response = await Ask(Client(gateway));

        Assert.Equal("OK", response.Text);
        Assert.Equal([Three, TimeSpan.FromSeconds(5)], _waits);
    }

    [Theory]
    [InlineData("0", 1)]
    [InlineData("0.2", 1)]
    [InlineData("12", 12)]
    [InlineData("60", 15)]
    [InlineData("soon", 3)]
    public async Task The_pause_a_gateway_asks_for_is_kept_between_one_and_fifteen_seconds(string retryAfter, double seconds)
    {
        var gateway = new FakeJunieGateway { OnChat = Replies(() => FakeJunieGateway.TurnedAway(retryAfter), Ok) };

        await Ask(Client(gateway));

        Assert.Equal([TimeSpan.FromSeconds(seconds)], _waits);
    }

    [Fact]
    public async Task A_retry_after_that_names_a_date_is_counted_from_now()
    {
        string date = (_clock.GetUtcNow() + TimeSpan.FromSeconds(10)).ToString("R", CultureInfo.InvariantCulture);
        var gateway = new FakeJunieGateway { OnChat = Replies(() => FakeJunieGateway.TurnedAway(date), Ok) };

        await Ask(Client(gateway));

        Assert.Equal([TimeSpan.FromSeconds(10)], _waits);
    }

    [Fact]
    public async Task Waiting_for_a_loading_engine_stops_at_the_budget_and_the_caller_gets_the_503()
    {
        var gateway = new FakeJunieGateway { OnChat = Replies(() => FakeJunieGateway.TurnedAway()) };

        ClientResultException failure = await Assert.ThrowsAsync<ClientResultException>(() => Ask(Client(gateway)));

        Assert.Equal(503, failure.Status);
        Assert.Equal(JunieRetryPolicy.LoadWaitBudget, TimeSpan.FromSeconds(180));
        Assert.Equal(JunieRetryPolicy.LoadWaitBudget, _waits.Aggregate(TimeSpan.Zero, (total, wait) => total + wait));
        Assert.All(_waits, wait => Assert.Equal(Three, wait));
        Assert.Equal(_waits.Count + 1, gateway.Questions.Count);
    }

    [Fact]
    public async Task A_wait_that_would_end_past_the_budget_is_not_started()
    {
        // The gateway asks for fifteen seconds each time: twelve waits end at 180 seconds, a thirteenth would end past it.
        var gateway = new FakeJunieGateway { OnChat = Replies(() => FakeJunieGateway.TurnedAway("15")) };

        await Assert.ThrowsAsync<ClientResultException>(() => Ask(Client(gateway)));

        Assert.Equal(12, _waits.Count);
        Assert.Equal(13, gateway.Questions.Count);
    }

    [Theory]
    [InlineData(500)]
    [InlineData(502)]
    [InlineData(504)]
    public async Task A_quick_gateway_error_is_sent_again_once(int status)
    {
        var gateway = new FakeJunieGateway
        {
            OnChat = Replies(() => TestDoubles.JsonReply("{\"detail\":\"hiccup\"}", (HttpStatusCode)status), Ok)
        };

        ChatResponse response = await Ask(Client(gateway));

        Assert.Equal("OK", response.Text);
        Assert.Equal([Two], _waits);
        Assert.Equal(2, gateway.Questions.Count);
    }

    [Fact]
    public async Task A_quick_gateway_error_that_comes_again_is_not_sent_a_third_time()
    {
        var gateway = new FakeJunieGateway { OnChat = Replies(() => TestDoubles.JsonReply("{\"detail\":\"broken\"}", HttpStatusCode.InternalServerError)) };

        ClientResultException failure = await Assert.ThrowsAsync<ClientResultException>(() => Ask(Client(gateway)));

        Assert.Equal(500, failure.Status);
        Assert.Equal([Two], _waits);
        Assert.Equal(2, gateway.Questions.Count);
    }

    [Fact]
    public async Task A_gateway_error_after_a_long_request_is_not_sent_again()
    {
        var gateway = new FakeJunieGateway
        {
            OnChat = (_, _, _) =>
            {
                _clock.Advance(TimeSpan.FromSeconds(31));
                return Task.FromResult(TestDoubles.JsonReply("{\"detail\":\"gave up\"}", HttpStatusCode.GatewayTimeout));
            }
        };

        ClientResultException failure = await Assert.ThrowsAsync<ClientResultException>(() => Ask(Client(gateway)));

        Assert.Equal(504, failure.Status);
        Assert.Empty(_waits);
        Assert.Single(gateway.Questions);
    }

    [Fact]
    public async Task A_quick_gateway_error_after_a_long_wait_for_the_load_is_still_sent_once_more()
    {
        // Twelve waits of three seconds (36 in all) and then an error that came at once: that try was quick, though the request has waited longer than thirty seconds.
        var gateway = new FakeJunieGateway
        {
            OnChat = (number, _, _) => Task.FromResult(number switch
            {
                <= 12 => FakeJunieGateway.TurnedAway(),
                13 or 14 => TestDoubles.JsonReply("{\"detail\":\"hiccup\"}", HttpStatusCode.InternalServerError),
                _ => Ok()
            })
        };

        ClientResultException failure = await Assert.ThrowsAsync<ClientResultException>(() => Ask(Client(gateway)));

        Assert.Equal(500, failure.Status);
        Assert.Equal(14, gateway.Questions.Count);
        Assert.Equal(Two, _waits[^1]);
    }

    [Fact]
    public async Task A_connection_that_breaks_at_once_is_tried_once_more()
    {
        var gateway = new FakeJunieGateway
        {
            OnChat = (number, _, _) => number == 1 ? throw new HttpRequestException("The connection was refused.") : Task.FromResult(Ok())
        };

        ChatResponse response = await Ask(Client(gateway));

        Assert.Equal("OK", response.Text);
        Assert.Equal([Two], _waits);
    }

    [Fact]
    public async Task A_connection_that_breaks_again_is_not_tried_a_third_time()
    {
        var gateway = new FakeJunieGateway { OnChat = (_, _, _) => throw new HttpRequestException("The connection was refused.") };

        await Assert.ThrowsAnyAsync<Exception>(() => Ask(Client(gateway)));

        Assert.Equal([Two], _waits);
        Assert.Equal(2, gateway.Questions.Count);
    }

    [Fact]
    public async Task A_connection_that_breaks_after_a_long_request_is_not_tried_again()
    {
        var gateway = new FakeJunieGateway
        {
            OnChat = (_, _, _) =>
            {
                _clock.Advance(TimeSpan.FromSeconds(45));
                throw new IOException("The connection was cut.");
            }
        };

        await Assert.ThrowsAnyAsync<Exception>(() => Ask(Client(gateway)));

        Assert.Empty(_waits);
        Assert.Single(gateway.Questions);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(408)]
    [InlineData(409)]
    [InlineData(422)]
    public async Task A_refused_key_or_unknown_model_is_never_sent_again(int status)
    {
        var gateway = new FakeJunieGateway { OnChat = Replies(() => TestDoubles.JsonReply("{\"detail\":\"no\"}", (HttpStatusCode)status)) };

        ClientResultException failure = await Assert.ThrowsAsync<ClientResultException>(() => Ask(Client(gateway)));

        Assert.Equal(status, failure.Status);
        Assert.Empty(_waits);
        Assert.Single(gateway.Questions);
    }

    [Fact]
    public async Task A_cancelled_request_is_never_sent_again()
    {
        using var cancel = new CancellationTokenSource();
        var gateway = new FakeJunieGateway
        {
            OnChat = async (_, _, token) =>
            {
                await cancel.CancelAsync();
                token.ThrowIfCancellationRequested();
                return Ok();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ask(Client(gateway), cancel.Token));

        Assert.Empty(_waits);
        Assert.Single(gateway.Questions);
    }

    [Fact]
    public async Task A_wait_that_is_cancelled_ends_the_request()
    {
        using var cancel = new CancellationTokenSource();
        var gateway = new FakeJunieGateway { OnChat = Replies(() => FakeJunieGateway.TurnedAway()) };
        IChatClient client = Client(gateway, async (_, token) =>
        {
            await cancel.CancelAsync();
            token.ThrowIfCancellationRequested();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Ask(client, cancel.Token));

        Assert.Single(gateway.Questions);
    }

    [Theory]
    [InlineData("junie", true)]
    [InlineData("magnitude", false)]
    [InlineData("openai", false)]
    [InlineData("ollama", false)]
    [InlineData(null, false)]
    public void Only_a_junie_node_gets_the_junie_retry_policy(string? api, bool junie)
    {
        ClientRetryPolicy? policy = OllamaNodeClient.RetryPolicyFor(api, NullLogger.Instance);

        Assert.Equal(junie, policy is JunieRetryPolicy);
        Assert.Equal(!junie, policy is null);
    }

    // ---- what is logged ----

    [Fact]
    public async Task A_retry_log_line_carries_the_status_and_the_delay_and_nothing_from_the_response()
    {
        const string Marker = "engine-text-marker-9z";
        var gateway = new FakeJunieGateway
        {
            OnChat = Replies(() => FakeJunieGateway.TurnedAway("5", body: "{\"detail\":\"" + Marker + "\"}"), Ok)
        };

        await Ask(Client(gateway));

        (Microsoft.Extensions.Logging.LogLevel level, string message) = Assert.Single(_retryLog.Entries);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Information, level);
        Assert.Equal("Junie Local answered 503; the request is sent again in 5 s.", message);
    }

    [Fact]
    public async Task A_retry_after_a_broken_connection_is_logged_without_the_text_of_the_failure()
    {
        const string Marker = "connection-marker-4k";
        var gateway = new FakeJunieGateway
        {
            OnChat = (number, _, _) => number == 1 ? throw new HttpRequestException(Marker) : Task.FromResult(Ok())
        };

        await Ask(Client(gateway));

        string message = Assert.Single(_retryLog.Messages);
        Assert.Equal("The connection to Junie Local failed; the request is sent again in 2 s.", message);
    }

    // ---- the wait a request has when a plan starts the load ----

    [Fact]
    public async Task A_plan_step_that_meets_the_load_the_warm_up_started_is_answered_after_it()
    {
        var gateway = new FakeJunieGateway { Lifecycle = true };
        FleetHealthMonitor monitor = Monitor(gateway);
        IChatClient client = Client(gateway, async (delay, token) =>
        {
            await Wait(delay, token);

            // The load ends while the step is waiting for the second time.
            if (_waits.Count == 2)
            {
                gateway.LoadFinished.TrySetResult();
                await gateway.LoadSettled.Task;
            }
        });

        Task warmUp = monitor.WarmAsync("fast");
        await gateway.LoadStarted.Task.WaitAsync(TimeSpan.FromSeconds(30));
        ChatResponse response = await Ask(client).WaitAsync(TimeSpan.FromSeconds(30));
        await warmUp.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("OK", response.Text);
        Assert.Equal(1, gateway.Loads);
        Assert.True(_waits.Count >= 2);
        Assert.All(_waits, wait => Assert.Equal(Three, wait));
        Assert.True((await monitor.GetNodeAsync("fast")).Ready);
    }

    // ---- the forced health question ----

    private FleetHealthMonitor Monitor(FakeJunieGateway gateway, string? api = "junie", Func<HttpRequestMessage, HttpStatusCode?>? refuse = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        var store = new FleetConfigStore(configuration);
        FleetNodeConfig node = api == "junie"
            ? new("fast", FakeJunieGateway.Address, FakeJunieGateway.Model, "worker", "standard", Api: "junie")
            : new("fast", "http://worker-b.example.test:11434/v1", "m", "worker", "standard", Api: api);
        store.Save(store.Current with { Nodes = [new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), node] });
        IHttpClientFactory clients = api == "junie" ? TestHttpClientFactory.Shared(gateway) : TestHttpClientFactory.Healthy(refuse: refuse);
        return new FleetHealthMonitor(FleetOptions.Load(configuration, store), clients, time: _clock) { PauseAsync = Wait };
    }

    [Fact]
    public async Task A_forced_probe_answered_with_503_waits_and_asks_again_until_it_answers()
    {
        var gateway = new FakeJunieGateway
        {
            Status = FakeJunieGateway.Unloaded,
            OnChat = Replies(() => FakeJunieGateway.TurnedAway("4"), () => FakeJunieGateway.TurnedAway(status: HttpStatusCode.TooManyRequests), Ok)
        };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Null(snapshot.Failure);
        Assert.Equal([TimeSpan.FromSeconds(4), Two], _waits);
        Assert.Equal(3, gateway.Questions.Count);
        Assert.Single(gateway.Questions.Distinct());
    }

    [Theory]
    [InlineData("0", 1)]
    [InlineData("30", 5)]
    public async Task The_pause_before_the_forced_question_is_asked_again_is_kept_between_one_and_five_seconds(string retryAfter, double seconds)
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded, OnChat = Replies(() => FakeJunieGateway.TurnedAway(retryAfter), Ok) };
        FleetHealthMonitor monitor = Monitor(gateway);

        await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.Equal([TimeSpan.FromSeconds(seconds)], _waits);
    }

    [Fact]
    public async Task A_forced_probe_that_keeps_getting_503_fails_with_inference_timeout_when_its_time_is_spent()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded, OnChat = Replies(() => FakeJunieGateway.TurnedAway()) };
        FleetHealthMonitor monitor = Monitor(gateway);
        // The question's own limit ends the wait the way a cancelled delay does.
        monitor.PauseAsync = (delay, token) =>
        {
            _waits.Add(delay);
            return _waits.Count < 5 ? Task.CompletedTask : Task.FromCanceled(new CancellationToken(canceled: true));
        };

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.False(snapshot.Ready);
        Assert.Equal("inference_timeout", snapshot.Failure);
        Assert.True(snapshot.ModelAvailable);
        Assert.Equal(5, gateway.Questions.Count);
    }

    [Fact]
    public async Task A_forced_probe_answered_with_another_error_is_not_asked_again()
    {
        var gateway = new FakeJunieGateway
        {
            Status = FakeJunieGateway.Idle,
            OnChat = Replies(() => TestDoubles.JsonReply("{\"detail\":\"broken\"}", HttpStatusCode.InternalServerError))
        };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.False(snapshot.Ready);
        Assert.Equal("inference_http_500", snapshot.Failure);
        Assert.Empty(_waits);
        Assert.Single(gateway.Questions);
    }

    [Fact]
    public async Task Another_engine_is_not_asked_again_after_a_503()
    {
        int questions = 0;
        FleetHealthMonitor monitor = Monitor(new FakeJunieGateway(), api: "openai", refuse: request =>
        {
            if (request.Method != HttpMethod.Post)
            {
                return null;
            }

            questions++;
            return HttpStatusCode.ServiceUnavailable;
        });

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.False(snapshot.Ready);
        Assert.Equal("inference_http_503", snapshot.Failure);
        Assert.Equal(1, questions);
        Assert.Empty(_waits);
    }

    // ---- the Retry-After header ----

    [Theory]
    [InlineData("7", 7)]
    [InlineData(" 7 ", 7)]
    [InlineData("12.5", 12.5)]
    [InlineData("0", 1)]
    [InlineData("-3", 3)]
    [InlineData("60", 15)]
    [InlineData("1e400", 3)]
    [InlineData("soon", 3)]
    [InlineData("", 3)]
    [InlineData(null, 3)]
    public void A_retry_after_value_is_read_as_seconds_and_kept_within_the_limits(string? value, double seconds)
    {
        TimeSpan delay = RetryAfter.Delay(value, _clock.GetUtcNow(), Three, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(15));

        Assert.Equal(TimeSpan.FromSeconds(seconds), delay);
    }

    [Fact]
    public void A_retry_after_date_that_has_passed_is_the_shortest_wait()
    {
        string passed = (_clock.GetUtcNow() - TimeSpan.FromMinutes(5)).ToString("R", CultureInfo.InvariantCulture);

        TimeSpan delay = RetryAfter.Delay(passed, _clock.GetUtcNow(), Three, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(15));

        Assert.Equal(TimeSpan.FromSeconds(1), delay);
    }
}
