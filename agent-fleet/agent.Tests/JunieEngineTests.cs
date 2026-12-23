using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace AgentFleet.Tests;

/// <summary>
/// What a Junie Local machine says about its model through its status (unloaded, loading, idle or busy), and what the fleet does
/// with it: a routine health check reads it and asks no question, a forced check of a busy engine counts it as answering without
/// asking and of any other asks as before, the state expires and is forgotten, a change of it is logged once, and a warm-up loads a
/// model that is unloaded. Nothing the engine writes as free text is kept or logged.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class JunieEngineTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly ScratchFolder _directory = new("fleet-junie-engine-", ScratchTeardown.Tolerant);
    private readonly JunieEnvironment _environment = new();
    private readonly ManualClock _clock = new();

    public void Dispose()
    {
        _environment.Dispose();
        _directory.Dispose();
    }

    // The monitor's logger, which a typed logger the tests can read.
    private sealed class MonitorLog : ILogger<FleetHealthMonitor>
    {
        public RecordingLogger Inner { get; } = new();

        public List<string> Messages => Inner.Messages;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Inner.Log(logLevel, eventId, state, exception, formatter);
    }

    private IConfiguration ConfigurationFile() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();

    private static FleetNodeConfig Hub => new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true);

    private static FleetNodeConfig Fast => new("fast", FakeJunieGateway.Address, FakeJunieGateway.Model, "worker", "standard", Api: "junie");

    private FleetHealthMonitor Monitor(FakeJunieGateway gateway, MonitorLog? log = null, params FleetNodeConfig[] more)
    {
        FleetConfigStore store = new(ConfigurationFile());
        store.Save(store.Current with { Nodes = [Hub, Fast, .. more] });
        return new FleetHealthMonitor(FleetOptions.Load(ConfigurationFile(), store), TestHttpClientFactory.Shared(gateway), time: _clock, logger: log);
    }

    private static EngineState? Parse(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return EngineStatus.Parse(document.RootElement, NodeApi.Junie, Now);
    }

    // ---- what a status says ----

    [Fact]
    public void A_status_with_the_model_unloaded_reads_as_unloaded()
    {
        EngineState state = Parse(FakeJunieGateway.Unloaded)!;

        Assert.Equal(EngineActivity.Unloaded, state.Activity);
        Assert.Equal(0, state.Running);
        Assert.Equal(0, state.Waiting);
        Assert.Equal(500000, state.ContextLimit);
        Assert.Equal(Now, state.ReadAtUtc);
    }

    [Fact]
    public void The_graphics_memory_of_a_model_that_is_not_loaded_is_a_stale_sample_and_is_not_given()
    {
        EngineState unloaded = Parse(FakeJunieGateway.Unloaded)!;
        EngineState loading = Parse(FakeJunieGateway.Loading)!;
        EngineState idle = Parse(FakeJunieGateway.Idle)!;

        Assert.Null(unloaded.GpuFreeMiB);
        Assert.Null(unloaded.GpuTotalMiB);
        Assert.Null(loading.GpuFreeMiB);
        Assert.Equal(14249, idle.GpuFreeMiB);
        Assert.Equal(16376, idle.GpuTotalMiB);
    }

    [Fact]
    public void A_loaded_model_with_nothing_running_reads_as_idle()
    {
        EngineState state = Parse(FakeJunieGateway.Idle)!;

        Assert.Equal(EngineActivity.Idle, state.Activity);
        Assert.Equal(0, state.Running);
        Assert.Equal(0, state.Waiting);
    }

    [Fact]
    public void A_loaded_model_with_one_request_running_and_one_waiting_reads_as_busy_with_the_counts()
    {
        EngineState state = Parse(FakeJunieGateway.Busy(waiting: 1))!;

        Assert.Equal(EngineActivity.Busy, state.Activity);
        Assert.Equal(1, state.Running);
        Assert.Equal(1, state.Waiting);
    }

    [Fact]
    public void A_loaded_model_with_one_request_running_reads_as_busy_with_none_waiting()
    {
        EngineState state = Parse(FakeJunieGateway.Busy())!;

        Assert.Equal(EngineActivity.Busy, state.Activity);
        Assert.Equal(1, state.Running);
        Assert.Equal(0, state.Waiting);
    }

    [Theory]
    [InlineData("{\"model\":{\"loaded\":true},\"inference\":{\"in_progress\":true}}", 1, null)]
    [InlineData("{\"model\":{\"loaded\":true},\"inference\":{\"in_flight\":3,\"queue_depth\":2}}", 1, 2)]
    [InlineData("{\"model\":{\"loaded\":true},\"inference\":{\"queue_depth\":1}}", null, 1)]
    public void A_request_that_runs_or_waits_makes_a_loaded_model_busy_whichever_field_says_so(string json, int? running, int? waiting)
    {
        EngineState state = Parse(json)!;

        Assert.Equal(EngineActivity.Busy, state.Activity);
        Assert.Equal(running, state.Running);
        Assert.Equal(waiting, state.Waiting);
    }

    [Theory]
    [InlineData("loading_model", "unloaded")]
    [InlineData("ready", "loading_model")]
    [InlineData("Loading", "ready")]
    public void A_model_that_is_loading_reads_as_loading(string phase, string windowsStatus)
    {
        EngineState state = Parse(FakeJunieGateway.StatusJson(loaded: false, phase: phase, windowsStatus: windowsStatus))!;

        Assert.Equal(EngineActivity.Loading, state.Activity);
    }

    [Fact]
    public void A_loaded_model_is_not_loading_whatever_the_phase_word_says()
    {
        EngineState state = Parse(FakeJunieGateway.StatusJson(loaded: true, phase: "loading_model", windowsStatus: "loading_model"))!;

        Assert.Equal(EngineActivity.Idle, state.Activity);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"model\":{\"loaded\":\"yes\"}}")]
    [InlineData("{\"model\":{}}")]
    [InlineData("{\"model\":[]}")]
    public void A_status_that_does_not_say_whether_the_model_is_loaded_reads_as_unknown(string json)
    {
        EngineState state = Parse(json)!;

        Assert.Equal(EngineActivity.Unknown, state.Activity);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"ready\"")]
    [InlineData("7")]
    [InlineData("null")]
    public void A_status_that_is_not_an_object_gives_no_state(string json)
    {
        Assert.Null(Parse(json));
    }

    [Fact]
    public void A_status_with_negative_or_odd_numbers_gives_no_numbers()
    {
        const string json = """
            {"model":{"loaded":true,"context_limit":1.5e10},
             "memory":{"gpu":{"totalMiB":"16376","freeMiB":-5}},
             "inference":{"in_progress":false,"in_flight":-1,"queue_depth":"two"}}
            """;

        EngineState state = Parse(json)!;

        Assert.Equal(EngineActivity.Idle, state.Activity);
        Assert.Null(state.Running);
        Assert.Null(state.Waiting);
        Assert.Null(state.GpuFreeMiB);
        Assert.Null(state.GpuTotalMiB);
        Assert.Null(state.ContextLimit);
    }

    [Fact]
    public void A_whole_number_written_with_a_fraction_is_read_as_the_nearest_whole_number()
    {
        EngineState state = Parse("{\"model\":{\"loaded\":true},\"memory\":{\"gpu\":{\"freeMiB\":1024.0}}}")!;

        Assert.Equal(1024, state.GpuFreeMiB);
    }

    [Fact]
    public void The_status_address_is_the_api_address_and_status_with_one_slash_between()
    {
        FleetNodeDefinition node = new("fast", new Uri("http://worker-a.example.test:19239/v1/"), "m", "worker", FleetTiers.Standard, false, false, Api: "junie");

        Assert.Equal("http://worker-a.example.test:19239/v1/status", EngineStatus.AddressOf(node).ToString());
    }

    // ---- what a health check does with it ----

    [Fact]
    public async Task A_routine_check_of_a_junie_machine_reads_its_status_and_asks_no_question()
    {
        _environment.UseKey(FakeJunieGateway.Key);
        var gateway = new FakeJunieGateway { RequiredKey = FakeJunieGateway.Key, Status = FakeJunieGateway.Idle };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Equal(["/v1/models", "/v1/status"], gateway.Paths);
        Assert.True(monitor.TryGetEngineState("fast", out EngineState? state));
        Assert.Equal(EngineActivity.Idle, state.Activity);
    }

    [Fact]
    public async Task Every_routine_check_reads_the_status_again()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Idle };
        FleetHealthMonitor monitor = Monitor(gateway);

        await monitor.GetNodeAsync("fast", forceProbe: true);
        _clock.Advance(TimeSpan.FromSeconds(10));
        await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.Equal(2, gateway.Paths.Count(path => path == "/v1/status"));
    }

    [Fact]
    public async Task A_check_the_gateway_refuses_reads_no_status()
    {
        _environment.UseKey("a-key-the-gateway-does-not-know");
        var gateway = new FakeJunieGateway { RequiredKey = FakeJunieGateway.Key, Status = FakeJunieGateway.Idle };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.Equal("unauthorized", snapshot.Failure);
        Assert.Equal(["/v1/models"], gateway.Paths);
        Assert.False(monitor.TryGetEngineState("fast", out _));
    }

    [Fact]
    public async Task A_magnitude_machine_is_never_asked_for_a_status()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Idle };
        var magnitude = new FleetNodeConfig("mag", "http://worker-b.example.test:10100/inference/v1", FakeJunieGateway.Model, "worker", "standard", Api: "magnitude");
        FleetHealthMonitor monitor = Monitor(gateway, null, magnitude);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("mag", forceProbe: true);
        await monitor.GetNodeAsync("mag", forceProbe: true, forceInferenceProbe: true);
        await monitor.WarmAsync("mag");

        Assert.True(snapshot.Ready);
        Assert.DoesNotContain(gateway.Paths, path => path.EndsWith("/status", StringComparison.Ordinal));
        Assert.False(monitor.TryGetEngineState("mag", out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<html>not found</html>")]
    [InlineData("[]")]
    [InlineData("")]
    public async Task A_status_the_fleet_cannot_read_leaves_the_machine_ready_and_its_state_unknown(string? status)
    {
        var gateway = new FakeJunieGateway { Status = status };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Null(snapshot.Failure);
        Assert.False(monitor.TryGetEngineState("fast", out _));
    }

    [Fact]
    public async Task A_state_that_can_no_longer_be_read_is_dropped()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Idle };
        FleetHealthMonitor monitor = Monitor(gateway);
        await monitor.GetNodeAsync("fast", forceProbe: true);
        Assert.True(monitor.TryGetEngineState("fast", out _));

        gateway.Status = null;
        _clock.Advance(TimeSpan.FromSeconds(10));
        await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.False(monitor.TryGetEngineState("fast", out _));
    }

    [Fact]
    public async Task The_status_read_carries_the_key_and_keeps_no_text_from_the_engine()
    {
        const string Marker = "free-text-marker-7q";
        _environment.UseKey(FakeJunieGateway.Key);
        var gateway = new FakeJunieGateway
        {
            RequiredKey = FakeJunieGateway.Key,
            Status = FakeJunieGateway.StatusJson(loaded: true, windowsStatus: "ready", detail: Marker + "-detail", warmupError: Marker + "-warmup")
        };
        var log = new MonitorLog();
        FleetHealthMonitor monitor = Monitor(gateway, log);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true);
        await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);
        await monitor.WarmAsync("fast");

        Assert.Contains("/v1/status", gateway.Paths);
        Assert.All(gateway.Seen, seen => Assert.Equal($"Bearer {FakeJunieGateway.Key}", seen.Authorization));
        Assert.True(monitor.TryGetEngineState("fast", out EngineState? state));
        string everything = JsonSerializer.Serialize(state) + JsonSerializer.Serialize(snapshot) + string.Join('\n', log.Messages);
        Assert.DoesNotContain(Marker, everything, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeJunieGateway.Model, JsonSerializer.Serialize(state), StringComparison.Ordinal);
        Assert.DoesNotContain(FakeJunieGateway.Key, everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_status_that_does_not_say_whether_the_model_is_loaded_is_kept_as_unknown()
    {
        var gateway = new FakeJunieGateway { Status = "{}" };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.True(monitor.TryGetEngineState("fast", out EngineState? state));
        Assert.Equal(EngineActivity.Unknown, state.Activity);
    }

    // ---- the forced question ----

    [Fact]
    public async Task A_forced_check_of_a_busy_junie_engine_counts_it_as_answering_without_asking()
    {
        var gateway = new FakeJunieGateway
        {
            Status = FakeJunieGateway.Busy(waiting: 1),
            OnChat = (_, _, _) => throw new InvalidOperationException("A question must not reach an engine that is busy.")
        };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Null(snapshot.Failure);
        Assert.Empty(gateway.Questions);
        Assert.Equal(["/v1/models", "/v1/status"], gateway.Paths);
    }

    [Fact]
    public async Task A_forced_check_of_an_unloaded_junie_engine_asks_the_question_that_loads_the_model()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Single(gateway.Questions);
    }

    [Fact]
    public async Task A_forced_check_of_an_idle_junie_engine_asks_as_before()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Idle };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Single(gateway.Questions);
    }

    [Fact]
    public async Task A_forced_check_whose_status_cannot_be_read_asks_as_before()
    {
        var gateway = new FakeJunieGateway { Status = null };
        FleetHealthMonitor monitor = Monitor(gateway);

        NodeHealthSnapshot snapshot = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);

        Assert.True(snapshot.Ready);
        Assert.Single(gateway.Questions);
    }

    // ---- how long a state is given ----

    [Fact]
    public async Task A_state_older_than_a_minute_is_not_given()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Idle };
        FleetHealthMonitor monitor = Monitor(gateway);
        await monitor.GetNodeAsync("fast", forceProbe: true);

        _clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True(monitor.TryGetEngineState("fast", out _));

        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.False(monitor.TryGetEngineState("fast", out EngineState? expired));
        Assert.Null(expired);
    }

    [Fact]
    public async Task Forgetting_the_machines_clears_the_states()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Idle };
        FleetHealthMonitor monitor = Monitor(gateway);
        await monitor.GetNodeAsync("fast", forceProbe: true);
        Assert.True(monitor.TryGetEngineState("fast", out _));

        monitor.Forget();

        Assert.False(monitor.TryGetEngineState("fast", out _));
    }

    [Fact]
    public async Task Forgetting_the_machines_makes_the_next_reading_a_first_one_that_is_not_logged_as_a_change()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded };
        var log = new MonitorLog();
        FleetHealthMonitor monitor = Monitor(gateway, log);
        await monitor.GetNodeAsync("fast", forceProbe: true);
        monitor.Forget();
        gateway.Status = FakeJunieGateway.Idle;
        _clock.Advance(TimeSpan.FromSeconds(10));

        await monitor.GetNodeAsync("fast", forceProbe: true);

        Assert.Empty(log.Messages);
    }

    // ---- what is logged ----

    [Fact]
    public async Task The_model_state_change_is_logged_once_per_change()
    {
        var gateway = new FakeJunieGateway();
        var log = new MonitorLog();
        FleetHealthMonitor monitor = Monitor(gateway, log);

        // The first reading only sets what the later ones are compared with.
        foreach (string status in new[]
        {
            FakeJunieGateway.Unloaded,
            FakeJunieGateway.Idle,
            FakeJunieGateway.Idle,
            FakeJunieGateway.Busy(),
            "{}",
            FakeJunieGateway.Busy(waiting: 2),
            FakeJunieGateway.Unloaded,
            FakeJunieGateway.Unloaded,
            FakeJunieGateway.Loading,
            FakeJunieGateway.Idle
        })
        {
            gateway.Status = status;
            _clock.Advance(TimeSpan.FromSeconds(10));
            await monitor.GetNodeAsync("fast", forceProbe: true);
        }

        Assert.Equal(
            [
                "Junie Local on fast: model loaded",
                "Junie Local on fast: model unloaded",
                "Junie Local on fast: model loading",
                "Junie Local on fast: model loaded"
            ],
            log.Messages);
    }

    // ---- the warm-up ----

    [Fact]
    public async Task Warming_a_junie_machine_whose_model_is_unloaded_asks_the_question_that_loads_it()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded };
        var log = new MonitorLog();
        FleetHealthMonitor monitor = Monitor(gateway, log);

        await monitor.WarmAsync("fast");

        Assert.Single(gateway.Questions);
        Assert.Contains("Junie Local on fast: loading the model ahead of the work that needs it.", log.Messages);
        Assert.True((await monitor.GetNodeAsync("fast")).Ready);
    }

    [Fact]
    public async Task Warming_a_junie_machine_whose_status_does_not_say_loads_it()
    {
        var gateway = new FakeJunieGateway { Status = "{}" };
        FleetHealthMonitor monitor = Monitor(gateway);

        await monitor.WarmAsync("fast");

        Assert.Single(gateway.Questions);
    }

    [Theory]
    [InlineData("idle")]
    [InlineData("busy")]
    [InlineData("loading")]
    public async Task A_loaded_or_busy_or_loading_engine_is_not_warmed(string state)
    {
        var gateway = new FakeJunieGateway
        {
            Status = state switch
            {
                "idle" => FakeJunieGateway.Idle,
                "busy" => FakeJunieGateway.Busy(waiting: 1),
                _ => FakeJunieGateway.Loading
            }
        };
        FleetHealthMonitor monitor = Monitor(gateway);

        await monitor.WarmAsync("fast");

        Assert.Equal(["/v1/status"], gateway.Paths);
    }

    [Fact]
    public async Task Warming_a_machine_whose_status_cannot_be_read_does_nothing()
    {
        var gateway = new FakeJunieGateway { Status = null };
        FleetHealthMonitor monitor = Monitor(gateway);

        await monitor.WarmAsync("fast");

        Assert.Equal(["/v1/status"], gateway.Paths);
    }

    [Fact]
    public async Task Warming_does_nothing_for_another_engine_a_machine_turned_off_or_a_name_that_is_not_configured()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded };
        var turnedOff = new FleetNodeConfig("off", "http://worker-c.example.test:19239/v1", FakeJunieGateway.Model, "worker", Vision: true, VisionMode: "off", Api: "junie");
        FleetHealthMonitor monitor = Monitor(gateway, null, turnedOff);

        await monitor.WarmAsync("hub");
        await monitor.WarmAsync("off");
        await monitor.WarmAsync("nobody");

        Assert.Empty(gateway.Seen);
    }

    [Fact]
    public async Task Warming_stops_when_the_caller_cancels()
    {
        var gateway = new FakeJunieGateway { Status = FakeJunieGateway.Unloaded };
        FleetHealthMonitor monitor = Monitor(gateway);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => monitor.WarmAsync("fast", cancelled.Token));

        Assert.Empty(gateway.Questions);
    }
}
