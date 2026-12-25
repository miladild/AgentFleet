using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace AgentFleet.Tests;

/// <summary>
/// The turn-off after a save: it starts only after a switch and with the setting on, runs in the background without holding up the
/// save, leaves engines alone while a plan runs or while the fleet has a request open to them, never fails the save, logs each
/// outcome and keeps the latest report for the Config panel. Also the request counter it reads, and the setting in the file.
/// </summary>
public sealed class EngineTurnOffTests
{
    private static readonly FleetNodeDefinition[] OllamaHub = [Node("hub", "http://127.0.0.1:11434/v1", "qwen3:14b")];
    private static readonly FleetNodeDefinition[] JunieHub = [Node("hub", "http://127.0.0.1:19239/v1", "Qwen4-35B", NodeApi.Junie)];

    private static FleetNodeDefinition Node(string name, string url, string model, string? api = null) =>
        new(name, new Uri(url), model, "test", FleetTiers.Standard, Vision: false, Fallback: true, Api: api);

    // Junie Local and Ollama on this computer, both answering at once unless a test says otherwise.
    private sealed class Engines : HttpMessageHandler
    {
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Done once an engine has been asked something.</summary>
        public TaskCompletionSource Asked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Hold { get; init; }

        public bool Throw { get; init; }

        public List<string> Paths { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Paths)
            {
                Paths.Add(request.RequestUri!.AbsolutePath);
            }

            Asked.TrySetResult();
            if (Throw)
            {
                throw new InvalidOperationException("broken handler");
            }

            if (Hold)
            {
                await Release.Task.WaitAsync(cancellationToken);
            }

            return request.RequestUri!.AbsolutePath switch
            {
                "/api/ps" => TestDoubles.JsonReply("{\"models\":[{\"name\":\"qwen3:14b\"}]}"),
                "/v1/unload" => TestDoubles.JsonReply("{\"status\":\"success\"}"),
                _ => TestDoubles.JsonReply("{}"),
            };
        }
    }

    private static EngineTurnOff TurnOff(Engines engines, RecordingLogger? logger = null, bool enabled = true, string? busy = null,
        Func<Uri, bool>? serving = null, GraphicsCardGuard? cardGuard = null) =>
        new(new EngineControl(new EngineControlSeams(
                () => new HttpClient(engines, disposeHandler: false),
                (_, _, _, _) => Task.FromResult<QuickProcess.Result?>(new(0, string.Empty, string.Empty, TimedOut: false)),
                () => null,
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(5))),
            new EngineTurnOffSeams(() => enabled, () => busy, serving ?? (_ => false), address => address.IsLoopback,
                cardGuard ?? new FakeCardComputer().Guard()),
            logger ?? new RecordingLogger());

    [Fact]
    public async Task A_switch_turns_off_the_old_engine_in_the_background_and_keeps_the_report()
    {
        var engines = new Engines();
        var logger = new RecordingLogger();
        EngineTurnOff turnOff = TurnOff(engines, logger);

        EngineTurnOffReport? started = turnOff.Start(JunieHub, OllamaHub, "llama3.2");
        await turnOff.Work;

        Assert.NotNull(started);
        Assert.Equal(EngineTurnOffReport.Running, started.State);
        EngineTurnOffReport done = Assert.IsType<EngineTurnOffReport>(turnOff.Latest);
        Assert.Equal(started.Id, done.Id);
        Assert.Equal(EngineTurnOffReport.Done, done.State);
        EngineTurnOffItem item = Assert.Single(done.Items);
        Assert.Equal(NodeApi.Junie, item.Engine);
        Assert.Equal(EngineTurnOffItem.TurnedOff, item.Outcome);
        Assert.Equal(["/v1/unload"], engines.Paths);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Information && entry.Message.Contains(item.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_save_does_not_wait_for_a_slow_engine()
    {
        var engines = new Engines { Hold = true };
        EngineTurnOff turnOff = TurnOff(engines);

        EngineTurnOffReport? started = turnOff.Start(OllamaHub, JunieHub, "llama3.2");

        Assert.NotNull(started);
        Assert.Equal(EngineTurnOffReport.Running, turnOff.Latest!.State);
        engines.Release.SetResult();
        await turnOff.Work;
        Assert.Equal(EngineTurnOffReport.Done, turnOff.Latest!.State);
    }

    [Fact]
    public void A_save_that_switches_nothing_starts_nothing()
    {
        var engines = new Engines();
        EngineTurnOff turnOff = TurnOff(engines);

        Assert.Null(turnOff.Start(OllamaHub, OllamaHub, "llama3.2"));
        Assert.Null(turnOff.Latest);
        Assert.Empty(engines.Paths);
    }

    [Fact]
    public void With_the_setting_off_a_switch_turns_nothing_off()
    {
        var engines = new Engines();
        EngineTurnOff turnOff = TurnOff(engines, enabled: false);

        Assert.Null(turnOff.Start(OllamaHub, JunieHub, "llama3.2"));
        Assert.Empty(engines.Paths);
    }

    [Fact]
    public async Task While_a_plan_runs_every_engine_is_left_on_with_the_reason()
    {
        var engines = new Engines();
        EngineTurnOff turnOff = TurnOff(engines, busy: "a plan is running or waiting to run");

        turnOff.Start(JunieHub, OllamaHub, "llama3.2");
        await turnOff.Work;

        EngineTurnOffItem item = Assert.Single(turnOff.Latest!.Items);
        Assert.Equal(EngineTurnOffItem.Skipped, item.Outcome);
        Assert.Equal("Did not turn off Junie Local on this computer: a plan is running or waiting to run.", item.Message);
        Assert.Empty(engines.Paths);
    }

    [Fact]
    public async Task An_engine_the_fleet_is_sending_a_request_to_is_left_on()
    {
        var engines = new Engines();
        EngineTurnOff turnOff = TurnOff(engines, serving: address => address.Port == 19239);

        turnOff.Start(JunieHub, OllamaHub, "llama3.2");
        await turnOff.Work;

        EngineTurnOffItem item = Assert.Single(turnOff.Latest!.Items);
        Assert.Equal(EngineTurnOffItem.Skipped, item.Outcome);
        Assert.Equal("Did not turn off Junie Local on this computer: the fleet is sending it a request right now.", item.Message);
        Assert.Empty(engines.Paths);
    }

    [Fact]
    public async Task An_engine_whose_answer_has_not_started_yet_is_left_on()
    {
        GraphicsCardGuard guard = new FakeCardComputer().Guard(JunieHub);
        var engines = new Engines();
        EngineTurnOff turnOff = TurnOff(engines, cardGuard: guard);

        using (CardLease request = await guard.ForEngineAsync(new Uri("http://127.0.0.1:19239/v1/chat/completions"), CancellationToken.None))
        {
            Assert.True(request.Verdict.Clear);
            turnOff.Start(JunieHub, OllamaHub, "llama3.2");
            await turnOff.Work;
        }

        EngineTurnOffItem item = Assert.Single(turnOff.Latest!.Items);
        Assert.Equal(EngineTurnOffItem.Skipped, item.Outcome);
        Assert.Equal("Did not turn off Junie Local on this computer: the fleet is sending it a request right now.", item.Message);
        Assert.Empty(engines.Paths);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_request_that_comes_while_an_engine_is_turned_off_waits_until_that_is_done(bool toOllama)
    {
        GraphicsCardGuard guard = new FakeCardComputer().Guard();
        var engines = new Engines { Hold = true };
        EngineTurnOff turnOff = TurnOff(engines, cardGuard: guard);
        turnOff.Start(toOllama ? OllamaHub : JunieHub, toOllama ? JunieHub : OllamaHub, "llama3.2");
        await engines.Asked.Task;

        Task<CardLease> request = toOllama
            ? guard.ForOllamaAsync(new Uri("http://127.0.0.1:11434/api/chat"), CancellationToken.None)
            : guard.ForEngineAsync(new Uri("http://127.0.0.1:19239/v1/chat/completions"), CancellationToken.None);
        Assert.False(request.IsCompleted);
        engines.Release.SetResult();

        using CardLease lease = await request;
        Assert.True(lease.Verdict.Clear);
        await turnOff.Work;
        Assert.Equal(EngineTurnOffItem.TurnedOff, Assert.Single(turnOff.Latest!.Items).Outcome);
    }

    [Fact]
    public async Task An_engine_that_breaks_the_turn_off_is_reported_and_logged_and_nothing_is_thrown()
    {
        var logger = new RecordingLogger();
        EngineTurnOff turnOff = TurnOff(new Engines { Throw = true }, logger);

        turnOff.Start(JunieHub, OllamaHub, "llama3.2");
        await turnOff.Work;

        EngineTurnOffItem item = Assert.Single(turnOff.Latest!.Items);
        Assert.Equal(EngineTurnOffItem.Failed, item.Outcome);
        Assert.StartsWith("Could not turn off Junie Local on this computer:", item.Message, StringComparison.Ordinal);
        Assert.Single(logger.Warnings);
    }

    [Fact]
    public async Task A_newer_save_keeps_its_report_when_an_older_turn_off_finishes_later()
    {
        var slow = new Engines { Hold = true };
        var turnOff = TurnOff(slow);
        EngineTurnOffReport first = turnOff.Start(OllamaHub, JunieHub, "llama3.2")!;
        Task firstWork = turnOff.Work;

        EngineTurnOffReport second = turnOff.Start(JunieHub, OllamaHub, "llama3.2")!;
        slow.Release.SetResult();
        await Task.WhenAll(firstWork, turnOff.Work);

        Assert.True(second.Id > first.Id);
        Assert.Equal(second.Id, turnOff.Latest!.Id);
    }

    [Fact]
    public void A_turn_off_that_cannot_start_does_not_fail_the_save()
    {
        var logger = new RecordingLogger();
        var turnOff = new EngineTurnOff(
            new EngineControl(EngineControlSeams.Real(() => new HttpClient())),
            new EngineTurnOffSeams(() => throw new InvalidOperationException("settings unreadable"), () => null, _ => false, _ => true, new FakeCardComputer().Guard()),
            logger);

        EngineTurnOffReport? report = ConfigEndpoints.StartEngineTurnOff(turnOff, OllamaHub, JunieHub, "llama3.2", logger);

        Assert.Null(report);
        Assert.Single(logger.Warnings);
        Assert.Null(ConfigEndpoints.StartEngineTurnOff(null, OllamaHub, JunieHub, "llama3.2", logger));
    }

    [Fact]
    public async Task The_report_is_sent_with_its_state_and_one_line_per_engine()
    {
        EngineTurnOff turnOff = TurnOff(new Engines());
        turnOff.Start(JunieHub, OllamaHub, "llama3.2");
        await turnOff.Work;

        using JsonDocument sent = JsonDocument.Parse(JsonSerializer.Serialize(ConfigEndpoints.EngineTurnOffPayload(turnOff.Latest)));

        JsonElement root = sent.RootElement;
        Assert.Equal(EngineTurnOffReport.Done, root.GetProperty("state").GetString());
        Assert.Equal(turnOff.Latest!.Id, root.GetProperty("id").GetInt64());
        JsonElement item = Assert.Single(root.GetProperty("items").EnumerateArray());
        Assert.Equal("junie", item.GetProperty("engine").GetString());
        Assert.Equal("turnedOff", item.GetProperty("outcome").GetString());
        Assert.StartsWith("Turned off Junie Local on this computer", item.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.Null(ConfigEndpoints.EngineTurnOffPayload(null));
    }

    [Fact]
    public void The_setting_is_on_unless_the_file_turns_it_off()
    {
        using var folder = new ScratchFolder("fleet-engines-");
        string path = folder.Combine("fleet.config.json");
        const string Start = "{\"triageModel\":\"t\",\"mode\":\"conservative\",\"planModeEnabled\":false,\"nodes\":[{\"name\":\"hub\"," +
            "\"url\":\"http://127.0.0.1:11434/v1\",\"model\":\"m\",\"purpose\":\"local\",\"tier\":\"heavy\",\"fallback\":true}],\"tools\":{}";

        Assert.True(TestFleetConfig.Open(path, Start + "}").Current.EngineSettings.TurnOffUnused);
        Assert.False(TestFleetConfig.Open(path, Start + ",\"engines\":{\"turnOffUnused\":false}}").Current.EngineSettings.TurnOffUnused);
    }

    [Fact]
    public void A_request_counts_until_it_ends_and_only_for_its_own_engine()
    {
        var requests = new EngineRequests();
        var junie = new Uri("http://127.0.0.1:19239/v1");

        IDisposable first = requests.Begin(junie);
        IDisposable second = requests.Begin(new Uri("http://127.0.0.1:19239/"));
        Assert.True(requests.IsServing(new Uri("http://127.0.0.1:19239/")));
        Assert.False(requests.IsServing(new Uri("http://127.0.0.1:11434/")));

        first.Dispose();
        first.Dispose();
        Assert.True(requests.IsServing(junie));
        second.Dispose();
        Assert.False(requests.IsServing(junie));
    }

    [Fact]
    public async Task A_node_client_counts_a_streamed_answer_until_its_stream_has_ended()
    {
        var requests = new EngineRequests();
        var endpoint = new Uri("http://127.0.0.1:19239/v1");
        var stream = new SteppedStream(requests, endpoint);
        var client = new EngineRequestCountingChatClient(stream, requests, endpoint);

        await using IAsyncEnumerator<ChatResponseUpdate> reader = client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]).GetAsyncEnumerator();
        Assert.True(await reader.MoveNextAsync());
        Assert.True(requests.IsServing(endpoint));
        Assert.False(await reader.MoveNextAsync());
        Assert.False(requests.IsServing(endpoint));

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);
        Assert.Equal([true], stream.ServingDuringAnswer);
        Assert.False(requests.IsServing(endpoint));
    }

    // A model that streams one update, and that notes whether its request was counted while it answered.
    private sealed class SteppedStream(EngineRequests requests, Uri endpoint) : ChatClientStub
    {
        public List<bool> ServingDuringAnswer { get; } = [];

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ServingDuringAnswer.Add(requests.IsServing(endpoint));
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "ok");
        }
    }
}
