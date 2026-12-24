using System.ClientModel;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// A model lab job has the graphics card of its computer to itself: every one-model engine and every Ollama model is off it first, and
/// until the lease is given back nothing else may load a model there. Nothing here reaches a real server.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class LabJobCardGuardTests : IDisposable
{
    private const string Holder = "a model is being taught on the same computer";
    private static readonly ChatMessage[] Hello = [new(ChatRole.User, "hello")];
    private static readonly Uri Ollama = new($"http://{FakeCardComputer.Host}:11434/");
    private static readonly Uri Junie = new(FakeCardComputer.JunieAddress);

    private readonly JunieEnvironment _environment = new();
    private readonly ScratchFolder _directory = new("fleet-lab-card-", ScratchTeardown.Tolerant);
    private int _pauses;

    public void Dispose()
    {
        _environment.Dispose();
        _directory.Dispose();
    }

    private GraphicsCardGuard Guard(FakeCardComputer computer, params FleetNodeDefinition[] machines)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(computer, disposeHandler: false), pause: (_, _) =>
        {
            Interlocked.Increment(ref _pauses);
            return Task.CompletedTask;
        });
        guard.UseMachines(machines);
        return guard;
    }

    private static Task<ChatResponse> AskAsync(FakeCardComputer computer, GraphicsCardGuard guard, FleetNodeDefinition node) =>
        OllamaNodeClient.Create(
            new OllamaNodeConnection(node.OpenAiEndpoint, node.Model, node.Api, 8192, TimeSpan.FromSeconds(30), Handler: computer, CardGuard: guard),
            NullLogger.Instance).GetResponseAsync(Hello);

    private static HttpClient Guarded(FakeCardComputer computer, GraphicsCardGuard guard, ILogger? logger = null) =>
        new(new OllamaCardGuardHandler(guard, logger ?? NullLogger.Instance, computer), disposeHandler: false);

    private static Task<HttpResponseMessage> LoadAsync(HttpClient client) =>
        client.PostAsJsonAsync(new Uri(Ollama, "api/generate"), new { model = "m", prompt = "hi" });

    [Fact]
    public async Task Every_engine_and_every_ollama_model_is_off_the_card_before_the_job_has_it()
    {
        var computer = new FakeCardComputer { JunieLoaded = true, StrataLoaded = true, OllamaLoaded = true };
        GraphicsCardGuard guard = Guard(computer, FakeCardComputer.Junie(), FakeCardComputer.Strata());

        using CardLease lease = await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
        Assert.Equal(3, lease.Verdict.Unloaded.Count);
        Assert.False(computer.JunieLoaded || computer.StrataLoaded || computer.OllamaLoaded);
    }

    [Fact]
    public async Task Magnitude_that_cannot_be_stopped_from_here_refuses_the_job_with_the_reason()
    {
        GraphicsCardGuard guard = Guard(new FakeCardComputer { MagnitudeLoaded = true }, FakeCardComputer.Magnitude());

        using CardLease lease = await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None);

        Assert.False(lease.Verdict.Clear);
        Assert.Contains("Magnitude", lease.Verdict.Reason, StringComparison.Ordinal);
        Assert.Null(guard.LabJobOn(Ollama));
    }

    [Theory]
    [InlineData(NodeApi.Junie)]
    [InlineData(NodeApi.Magnitude)]
    [InlineData(NodeApi.Strata)]
    [InlineData(NodeApi.Ollama)]
    public async Task While_the_job_has_the_card_a_request_to_any_server_there_is_refused_at_once_with_the_reason(string api)
    {
        var computer = new FakeCardComputer();
        FleetNodeDefinition node = api switch
        {
            NodeApi.Junie => FakeCardComputer.Junie(),
            NodeApi.Magnitude => FakeCardComputer.Magnitude(),
            NodeApi.Strata => FakeCardComputer.Strata(),
            _ => FakeCardComputer.Ollama()
        };

        // No engine is known to the guard: the Ollama request then skips every other check, and must not skip this one.
        GraphicsCardGuard guard = Guard(computer);
        using (CardLease lease = await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None))
        {
            Assert.True(lease.Verdict.Clear);
            _pauses = 0;

            Exception refused = await Assert.ThrowsAnyAsync<Exception>(() => AskAsync(computer, guard, node));

            Assert.Contains(Holder, refused.Message, StringComparison.Ordinal);
            Assert.Equal(0, _pauses);
            Assert.DoesNotContain(computer.Seen, seen => seen.EndsWith("/chat/completions", StringComparison.Ordinal) || seen.EndsWith("/api/chat", StringComparison.Ordinal));
        }

        Assert.Equal("OK", (await AskAsync(computer, guard, node)).Text);
    }

    [Fact]
    public async Task A_second_job_is_refused_and_does_not_end_the_hold_of_the_first()
    {
        GraphicsCardGuard guard = Guard(new FakeCardComputer());
        using CardLease first = await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None);

        using (CardLease second = await guard.ForLabJobAsync(Ollama, "another job", CancellationToken.None))
        {
            Assert.False(second.Verdict.Clear);
        }

        Assert.Equal(Holder, guard.LabJobOn(Junie));
    }

    [Fact]
    public async Task The_job_waits_for_an_ollama_request_that_is_on_its_way_and_a_job_that_is_cancelled_holds_nothing()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = Guard(computer);
        CardVerdict? during = null;
        computer.DuringOllamaChat = async () =>
        {
            using CardLease lease = await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None);
            during = lease.Verdict;
        };

        await AskAsync(computer, guard, FakeCardComputer.Ollama());

        Assert.False(during?.Clear);
        Assert.Contains("waiting for an answer from Ollama", during?.Reason, StringComparison.Ordinal);
        Assert.Null(guard.LabJobOn(Ollama));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => guard.ForLabJobAsync(Ollama, Holder, cancelled.Token));
        Assert.Null(guard.LabJobOn(Ollama));
    }

    [Fact]
    public async Task A_job_that_asks_ollama_lets_its_own_requests_through_and_no_others()
    {
        var computer = new FakeCardComputer { JunieLoaded = true };
        GraphicsCardGuard guard = Guard(computer, FakeCardComputer.Junie());
        using HttpClient client = Guarded(computer, guard);
        using CardLease lease = await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None, asksOllama: true);
        Assert.False(computer.JunieLoaded);

        Assert.Equal(HttpStatusCode.Conflict, (await LoadAsync(client)).StatusCode);
        using (lease.OwnRequests())
        {
            Assert.Equal(HttpStatusCode.OK, (await LoadAsync(client)).StatusCode);
            await Assert.ThrowsAsync<ClientResultException>(() => AskAsync(computer, guard, FakeCardComputer.Junie()));

            Task<HttpResponseMessage> somebodyElse;
            using (ExecutionContext.SuppressFlow())
            {
                somebodyElse = Task.Run(() => LoadAsync(client));
            }

            Assert.Equal(HttpStatusCode.Conflict, (await somebodyElse).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await LoadAsync(client)).StatusCode);
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task An_engine_that_loaded_again_between_two_questions_of_the_job_is_unloaded_before_the_next()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = Guard(computer, FakeCardComputer.Junie());
        using HttpClient client = Guarded(computer, guard);
        using CardLease lease = await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None, asksOllama: true);
        computer.JunieLoaded = true;

        using IDisposable own = lease.OwnRequests();
        await LoadAsync(client);

        Assert.False(computer.JunieLoaded);
    }

    [Fact]
    public async Task A_job_that_does_not_ask_ollama_cannot_let_requests_through()
    {
        using CardLease lease = await Guard(new FakeCardComputer()).ForLabJobAsync(Ollama, Holder, CancellationToken.None);

        Assert.Throws<InvalidOperationException>(() => lease.OwnRequests());
    }

    [Fact]
    public async Task Requests_that_do_not_need_the_card_and_other_computers_go_on_as_usual()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = Guard(computer);
        using HttpClient client = Guarded(computer, guard);
        using CardLease lease = await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None);

        Assert.True((await client.GetAsync(new Uri(Ollama, "api/ps"))).IsSuccessStatusCode);
        Assert.True((await client.PostAsJsonAsync(new Uri(Ollama, "api/generate"), new { model = "m", keep_alive = 0 })).IsSuccessStatusCode);
        Assert.True((await client.PostAsJsonAsync(new Uri(Ollama, "api/chat"), new { model = "m", options = new { num_gpu = 0 } })).IsSuccessStatusCode);
        Assert.True((await client.PostAsJsonAsync("http://worker-b.example.test:11434/api/chat", new { model = "m" })).IsSuccessStatusCode);
    }

    // ---- the health monitor ----

    private FleetHealthMonitor Monitor(FakeCardComputer computer, GraphicsCardGuard guard, ILogger<FleetHealthMonitor> logger, FleetNodeConfig node)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        FleetConfigStore store = new(configuration);
        store.Save(store.Current with { Nodes = [new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true), node] });
        return new FleetHealthMonitor(FleetOptions.Load(configuration, store), TestHttpClientFactory.Shared(computer), logger: logger, cardGuard: guard);
    }

    [Theory]
    [InlineData(FakeCardComputer.JunieAddress, FakeCardComputer.Model, "junie")]
    [InlineData(FakeCardComputer.OllamaMachine, FakeCardComputer.OllamaModel, "ollama")]
    public async Task A_machine_whose_card_a_job_has_is_in_use_and_not_failed_and_is_asked_again_afterwards(string address, string model, string api)
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = Guard(computer);
        var logger = new LevelLogger();
        FleetHealthMonitor monitor = Monitor(computer, guard, logger, new FleetNodeConfig("fast", address, model, "worker", "standard", Api: api));

        using (await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None))
        {
            foreach (bool forced in new[] { false, true })
            {
                NodeHealthSnapshot during = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: forced);
                Assert.True(during.Ready);
                Assert.Equal(NodeHealthSnapshot.InUseByLabJob, during.Failure);
            }

            Assert.False(computer.JunieLoaded || computer.OllamaLoaded);
        }

        Assert.DoesNotContain(logger.Levels, level => level >= LogLevel.Warning);
        NodeHealthSnapshot after = await monitor.GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true);
        Assert.True(after.Ready);
        Assert.Null(after.Failure);
    }

    [Fact]
    public async Task A_refused_request_during_a_job_is_not_logged_as_an_error()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = Guard(computer);
        var logger = new LevelLogger();
        using CardLease lease = await guard.ForLabJobAsync(Ollama, Holder, CancellationToken.None);

        await LoadAsync(Guarded(computer, guard, logger));

        Assert.Equal([LogLevel.Information], logger.Levels);
    }

    private sealed class LevelLogger : ILogger<FleetHealthMonitor>
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }
}
