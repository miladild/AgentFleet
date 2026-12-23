using System.ClientModel;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// A machine whose engine is Strata: how it is asked, checked, warmed up, listed, switched away from and turned off, and what the setup
/// checklist says about it. Every server here is a fake.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class StrataNodeTests : IDisposable
{
    private static readonly ChatMessage[] Hello = [new(ChatRole.User, "hello")];
    private static readonly Uri StrataRoot = new($"http://{FakeCardComputer.Host}:8080/");

    private readonly ScratchFolder _directory = new("fleet-strata-", ScratchTeardown.Tolerant);
    private readonly JunieEnvironment _environment = new();

    public void Dispose()
    {
        _environment.Dispose();
        _directory.Dispose();
    }

    private FleetHealthMonitor Monitor(FakeCardComputer computer, GraphicsCardGuard? guard = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(_directory, "fleet.config.json") })
            .Build();
        var store = new FleetConfigStore(configuration);
        store.Save(store.Current with
        {
            Nodes =
            [
                new("hub", "http://hub.example.test/v1", "m", "hub", "heavy", Fallback: true),
                new("fast", FakeCardComputer.StrataAddress, FakeCardComputer.Model, "worker", "standard", Api: "strata"),
                new("small", FakeCardComputer.OllamaMachine, FakeCardComputer.OllamaModel, "worker", "standard")
            ]
        });
        return new FleetHealthMonitor(FleetOptions.Load(configuration, store), TestHttpClientFactory.Shared(computer), cardGuard: guard)
        {
            PauseAsync = (_, _) => Task.CompletedTask
        };
    }

    // ---- requests ----

    [Theory]
    [InlineData(NodeThinking.Off, true)]
    [InlineData(NodeThinking.Model, false)]
    public async Task Thinking_off_is_sent_both_as_the_effort_and_as_the_template_switch(string thinking, bool sent)
    {
        var computer = new FakeCardComputer();
        IChatClient client = OllamaNodeClient.Create(
            new OllamaNodeConnection(new Uri(FakeCardComputer.StrataAddress), FakeCardComputer.Model, "strata", 8192, TimeSpan.FromSeconds(30), thinking, computer),
            NullLogger.Instance);

        await client.GetResponseAsync(Hello);

        using JsonDocument body = JsonDocument.Parse(Assert.Single(computer.StrataQuestions));
        Assert.Equal(sent, body.RootElement.TryGetProperty("reasoning_effort", out JsonElement effort) && effort.GetString() == "none");
        Assert.Equal(sent, body.RootElement.TryGetProperty("chat_template_kwargs", out JsonElement kwargs) &&
                           kwargs.GetProperty("enable_thinking").ValueKind == JsonValueKind.False);
    }

    [Fact]
    public async Task A_request_turned_away_with_503_is_sent_again()
    {
        var computer = new FakeCardComputer { ChatsTurnedAway = 1 };
        IChatClient client = OllamaNodeClient.Create(
            new OllamaNodeConnection(new Uri(FakeCardComputer.StrataAddress), FakeCardComputer.Model, "strata", 8192, TimeSpan.FromSeconds(30), Handler: computer),
            NullLogger.Instance);

        Assert.Equal("OK", (await client.GetResponseAsync(Hello)).Text);
        Assert.Equal(2, computer.Count("8080 /v1/chat/completions"));
    }

    [Fact]
    public void Strata_gets_the_retry_rules_that_wait_for_a_model_to_load() =>
        Assert.IsType<JunieRetryPolicy>(OllamaNodeClient.RetryPolicyFor("strata", NullLogger.Instance));

    // ---- status, health and warm-up ----

    [Theory]
    [InlineData(true, 0, nameof(EngineActivity.Idle))]
    [InlineData(true, 3, nameof(EngineActivity.Busy))]
    [InlineData(false, 0, nameof(EngineActivity.Unloaded))]
    [InlineData(false, 1, nameof(EngineActivity.Loading))]
    public void The_status_says_what_the_model_is_doing(bool loaded, int inFlight, string expected)
    {
        using JsonDocument status = JsonDocument.Parse(FakeCardComputer.StatusJson(loaded, inFlight));

        EngineState state = EngineStatus.Parse(status.RootElement, "strata", DateTimeOffset.UnixEpoch)!;

        Assert.Equal(expected, state.Activity.ToString());
        Assert.Equal(Math.Min(inFlight, 1), state.Running);
        Assert.Equal(Math.Max(0, inFlight - 1), state.Waiting);
        Assert.Equal(65536, state.ContextLimit);
        Assert.Equal(loaded ? 6000 : null, state.GpuFreeMiB);
        Assert.Equal(loaded ? 16000 : null, state.GpuTotalMiB);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"loaded\":\"yes\",\"activity\":null,\"concurrency\":[],\"machine\":{\"gpu\":null}}")]
    public void A_status_with_missing_or_odd_fields_leaves_them_out(string document)
    {
        using JsonDocument status = JsonDocument.Parse(document);

        Assert.Equal(new EngineState(EngineActivity.Unknown, null, null, null, null, null, DateTimeOffset.UnixEpoch),
            EngineStatus.Parse(status.RootElement, "strata", DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public async Task A_routine_check_reads_the_model_list_and_the_status_and_loads_nothing()
    {
        var computer = new FakeCardComputer();
        FleetHealthMonitor monitor = Monitor(computer);

        Assert.True((await monitor.GetNodeAsync("fast", forceProbe: true)).Ready);

        Assert.Equal(["8080 /v1/models", "8080 /v1/status"], computer.Seen);
        Assert.True(monitor.TryGetEngineState("fast", out EngineState? state));
        Assert.Equal(EngineActivity.Unloaded, state.Activity);
    }

    [Fact]
    public async Task Warming_loads_the_model_after_the_ollama_beside_it_left_the_card_and_waits_out_a_503()
    {
        var computer = new FakeCardComputer { OllamaLoaded = true, ChatsTurnedAway = 2 };
        FleetHealthMonitor monitor = Monitor(computer, computer.Guard());

        await monitor.WarmAsync("fast");

        Assert.True(computer.StrataLoaded);
        Assert.False(computer.BothOnCard);
        Assert.Contains("\"enable_thinking\":false", Assert.Single(computer.StrataQuestions), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_busy_strata_counts_as_answering_a_forced_question()
    {
        var computer = new FakeCardComputer { Status = FakeCardComputer.StatusJson(loaded: true, inFlight: 1) };

        Assert.True((await Monitor(computer).GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true)).Ready);

        Assert.Empty(computer.StrataQuestions);
    }

    [Fact]
    public async Task An_empty_model_list_is_not_a_missing_model_since_the_next_request_starts_the_engine()
    {
        var computer = new FakeCardComputer { ListsNothing = true };

        Assert.True((await Monitor(computer).GetNodeAsync("fast", forceProbe: true, forceInferenceProbe: true)).Ready);
        Assert.Single(computer.StrataQuestions);
    }

    [Fact]
    public async Task A_routine_check_of_the_ollama_beside_strata_asks_no_question()
    {
        var computer = new FakeCardComputer { StrataLoaded = true };
        FleetHealthMonitor monitor = Monitor(computer, computer.Guard(FakeCardComputer.Strata()));

        Assert.True((await monitor.GetNodeAsync("small", forceProbe: true)).Ready);

        Assert.Equal(["11434 /api/tags"], computer.Seen);
        Assert.True(computer.StrataLoaded);
    }

    // ---- switching and turning off ----

    [Fact]
    public void Switching_away_from_strata_names_it_as_the_engine_to_turn_off()
    {
        EngineTarget target = Assert.Single(EngineSwitch.Targets([FakeCardComputer.Strata()],
            [FakeCardComputer.Strata() with { OpenAiEndpoint = new Uri(FakeCardComputer.OllamaMachine), Api = null }], null, _ => false));

        Assert.Equal(NodeApi.Strata, target.Api);
        Assert.Equal(StrataRoot, target.Root);
    }

    [Fact]
    public void A_change_from_a_plain_openai_server_to_strata_at_the_same_address_is_a_switch() =>
        Assert.True(EngineSwitch.Switched([FakeCardComputer.Strata() with { Api = "openai" }], [FakeCardComputer.Strata()]));

    private static Task<EngineTurnOffItem> TurnOffAsync(FakeCardComputer computer) =>
        new EngineControl(new EngineControlSeams(() => new HttpClient(computer, disposeHandler: false), (_, _, _, _) => Task.FromResult<QuickProcess.Result?>(null),
            () => null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5)))
            .TurnOffAsync(new EngineTarget(NodeApi.Strata, StrataRoot, false, "on machine \"fast\"", []), CancellationToken.None);

    [Fact]
    public async Task Turning_strata_off_on_another_computer_unloads_its_model()
    {
        _environment.UseStrataKey("test-key-1");
        var computer = new FakeCardComputer { StrataLoaded = true };

        EngineTurnOffItem first = await TurnOffAsync(computer);
        EngineTurnOffItem second = await TurnOffAsync(computer);

        Assert.Equal((EngineTurnOffItem.TurnedOff, EngineTurnOffItem.Nothing), (first.Outcome, second.Outcome));
        Assert.False(computer.StrataLoaded);
        Assert.Equal("Bearer test-key-1", computer.UnloadHeaders[0].Authorization);
    }

    [Fact]
    public async Task A_strata_that_is_not_turned_off_says_why()
    {
        EngineTurnOffItem busy = await TurnOffAsync(new FakeCardComputer { BusyUnloads = 1 });
        EngineTurnOffItem key = await TurnOffAsync(new FakeCardComputer { UnloadReply = () => TestDoubles.JsonReply("{}", HttpStatusCode.Unauthorized) });
        EngineTurnOffItem unsure = await TurnOffAsync(new FakeCardComputer { UnloadReply = () => TestDoubles.JsonReply("{\"status\":\"unsupported\",\"loaded\":true}") });
        EngineTurnOffItem silent = await TurnOffAsync(new FakeCardComputer { StrataDown = SocketError.TimedOut });
        EngineTurnOffItem stopped = await TurnOffAsync(new FakeCardComputer { StrataDown = SocketError.ConnectionRefused });

        Assert.Equal(EngineTurnOffItem.Skipped, busy.Outcome);
        Assert.Equal(EngineTurnOffItem.Failed, key.Outcome);
        Assert.Contains(NodeApi.StrataKeyVariable, key.Message, StringComparison.Ordinal);
        Assert.Equal(EngineTurnOffItem.Failed, unsure.Outcome);
        Assert.Equal(EngineTurnOffItem.Failed, silent.Outcome);
        Assert.Equal(EngineTurnOffItem.Nothing, stopped.Outcome);
    }

    // ---- lists and the setup checklist ----

    [Fact]
    public async Task The_machines_view_lists_stratas_model()
    {
        var seams = new MachineInventorySeams(() => [FakeCardComputer.Strata()], TestHttpClientFactory.Shared(new FakeCardComputer()), "model-list", null!,
            _ => Task.FromResult(MachineHardware.Unknown("not read")), _ => false, TimeProvider.System);

        MachineView machine = Assert.Single((await new MachineInventory(seams).ReadAsync(refresh: false, CancellationToken.None)).Machines);

        Assert.Equal("strata", machine.Api);
        Assert.True(machine.Reachable);
        Assert.Equal(FakeCardComputer.Model, Assert.Single(machine.Models!).Name);
        Assert.Empty(machine.Missing);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_model_list_check_sends_the_key_only_to_a_saved_strata_machine(bool saved)
    {
        _environment.UseStrataKey("test-key-1");
        string? authorization = null;
        var handler = new ReplyHandler(request =>
        {
            authorization = request.Headers.Authorization?.ToString();
            return TestDoubles.JsonReply("{\"data\":[{\"id\":\"strata-model-a\"}]}");
        });

        await ConfigEndpoints.InstalledModelsResultAsync(new Uri(FakeCardComputer.StrataAddress), TestHttpClientFactory.Shared(handler), CancellationToken.None,
            "strata", [saved ? FakeCardComputer.Strata() : FakeCardComputer.Strata() with { Api = "magnitude" }]);

        Assert.Equal("/v1/models", Assert.Single(handler.Requests)!.AbsolutePath);
        Assert.Equal(saved ? "Bearer test-key-1" : null, authorization);
    }

    [Theory]
    [InlineData("strata", "Strata")]
    [InlineData("openai", "OpenAI-compatible server")]
    public void An_unreachable_machine_on_another_computer_gets_no_ollama_advice(string api, string engine)
    {
        SetupCheck check = FleetSetupService.NodeCheck(FakeCardComputer.Strata() with { Api = api },
            new NodeHealthSnapshot("fast", FakeCardComputer.Model, false, false, false, DateTimeOffset.UtcNow, "unreachable"), true,
            FleetSetupService.Hub(Array.Empty<string>()));

        Assert.Contains(engine, check.Title, StringComparison.Ordinal);
        Assert.DoesNotContain("Ollama", check.Title + check.Detail + check.Fix, StringComparison.Ordinal);
        Assert.Null(check.Command);
        Assert.Equal(api == "strata", check.Fix!.Contains(NodeApi.StrataKeyVariable, StringComparison.Ordinal));
    }
}
