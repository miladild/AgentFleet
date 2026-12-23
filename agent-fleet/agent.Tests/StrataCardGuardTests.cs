using System.ClientModel;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// A Strata server and an Ollama on one computer never hold the graphics card together, whichever of the two the fleet asks. Before a
/// request to Strata the Ollama is cleared; before a request that makes the Ollama load a model Strata is asked to unload, and anything
/// but a clear yes refuses the request. All of it is over HTTP, so it is the same for another computer. Nothing here reaches a real server.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class StrataCardGuardTests : IDisposable
{
    private static readonly ChatMessage[] Hello = [new(ChatRole.User, "hello")];
    private static readonly Uri OllamaChat = new($"http://{FakeCardComputer.Host}:11434/api/chat");
    private const string StrataChat = "8080 /v1/chat/completions";
    private const string OllamaChatSeen = "11434 /api/chat";

    private readonly JunieEnvironment _environment = new();

    public void Dispose() => _environment.Dispose();

    private static IChatClient Client(FakeCardComputer computer, GraphicsCardGuard? guard, FleetNodeDefinition node, bool processorOnly = false) =>
        OllamaNodeClient.Create(
            new OllamaNodeConnection(node.OpenAiEndpoint, node.Model, node.Api, 8192, TimeSpan.FromSeconds(30), Handler: computer, CardGuard: guard,
                ProcessorOnly: processorOnly),
            NullLogger.Instance);

    private static HttpClient Guarded(FakeCardComputer computer, GraphicsCardGuard guard) =>
        new(new OllamaCardGuardHandler(guard, NullLogger.Instance, computer), disposeHandler: false);

    [Fact]
    public async Task Requests_that_take_turns_between_the_two_never_have_both_on_the_card()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = computer.Guard(FakeCardComputer.Strata(), FakeCardComputer.Ollama());
        IChatClient strata = Client(computer, guard, FakeCardComputer.Strata());
        IChatClient ollama = Client(computer, guard, FakeCardComputer.Ollama());

        for (int turn = 0; turn < 3; turn++)
        {
            await strata.GetResponseAsync(Hello);
            Assert.True(computer.StrataLoaded);
            await ollama.GetResponseAsync(Hello);
            Assert.True(computer.OllamaLoaded);
        }

        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task A_request_to_strata_waits_while_an_ollama_answer_is_on_its_way_and_is_refused_when_it_takes_too_long()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = computer.Guard(FakeCardComputer.Strata(), FakeCardComputer.Ollama());
        ClientResultException? refused = null;
        computer.DuringOllamaChat = async () =>
            refused = await Assert.ThrowsAsync<ClientResultException>(() => Client(computer, guard, FakeCardComputer.Strata()).GetResponseAsync(Hello));

        await Client(computer, guard, FakeCardComputer.Ollama()).GetResponseAsync(Hello);

        Assert.Equal(409, refused?.Status);
        Assert.Equal(0, computer.Count(StrataChat));
        Assert.False(computer.BothOnCard);

        // Once the answer is there the card can change hands.
        computer.DuringOllamaChat = null;
        await Client(computer, guard, FakeCardComputer.Strata()).GetResponseAsync(Hello);
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task Strata_is_asked_to_unload_with_its_key_and_a_json_body()
    {
        _environment.UseStrataKey("test-key-1");
        var computer = new FakeCardComputer { StrataLoaded = true };

        await Client(computer, computer.Guard(FakeCardComputer.Strata()), FakeCardComputer.Ollama()).GetResponseAsync(Hello);

        Assert.Equal(("Bearer test-key-1", "application/json"), Assert.Single(computer.UnloadHeaders));
        Assert.False(computer.StrataLoaded);
    }

    [Fact]
    public async Task A_strata_that_is_busy_for_a_moment_is_waited_for()
    {
        var computer = new FakeCardComputer { StrataLoaded = true, BusyUnloads = 3 };

        await Client(computer, computer.Guard(FakeCardComputer.Strata()), FakeCardComputer.Ollama()).GetResponseAsync(Hello);

        Assert.Equal(4, computer.Count("8080 /v1/unload"));
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task A_strata_that_stays_busy_refuses_the_ollama_request_as_a_failure_a_step_waits_out()
    {
        var computer = new FakeCardComputer { StrataLoaded = true, BusyUnloads = int.MaxValue };

        Exception refused = await Assert.ThrowsAnyAsync<Exception>(
            () => Client(computer, computer.Guard(FakeCardComputer.Strata()), FakeCardComputer.Ollama()).GetResponseAsync(Hello));

        Assert.True(MachineAssignment.IsTransient(refused));
        Assert.Equal(0, computer.Count(OllamaChatSeen));
    }

    public static TheoryData<string, HttpStatusCode, string> AnswersThatAreNotAYes => new()
    {
        { "{\"status\":\"unsupported\",\"loaded\":true}", HttpStatusCode.OK, "did not confirm" },
        { "{\"status\":\"unloaded\",\"loaded\":true}", HttpStatusCode.OK, "did not confirm" },
        { "{}", HttpStatusCode.OK, "did not confirm" },
        { "not json", HttpStatusCode.OK, "did not confirm" },
        { "{}", HttpStatusCode.Unauthorized, NodeApi.StrataKeyVariable },
        { "{}", HttpStatusCode.NotFound, "HTTP 404" },
        { "{}", HttpStatusCode.ServiceUnavailable, "HTTP 503" }
    };

    [Theory]
    [MemberData(nameof(AnswersThatAreNotAYes))]
    public async Task Any_answer_but_a_clear_yes_refuses_the_ollama_request_with_the_reason(string body, HttpStatusCode status, string reason)
    {
        var computer = new FakeCardComputer { StrataLoaded = true, UnloadReply = () => TestDoubles.JsonReply(body, status) };

        using CardLease lease = await computer.Guard(FakeCardComputer.Strata()).ForOllamaAsync(OllamaChat, CancellationToken.None);

        Assert.False(lease.Verdict.Clear);
        Assert.Contains(reason, lease.Verdict.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeCardComputer.Host, lease.Verdict.Reason, StringComparison.Ordinal);
        Assert.Equal(1, computer.Count("8080 /v1/unload"));
    }

    [Theory]
    [InlineData(SocketError.ConnectionRefused, true)]
    [InlineData(SocketError.TimedOut, false)]
    [InlineData(SocketError.HostUnreachable, false)]
    public async Task Only_a_refused_connection_counts_as_a_strata_that_is_not_running(SocketError error, bool clear)
    {
        var computer = new FakeCardComputer { StrataDown = error };

        using CardLease lease = await computer.Guard(FakeCardComputer.Strata()).ForOllamaAsync(OllamaChat, CancellationToken.None);

        Assert.Equal(clear, lease.Verdict.Clear);
    }

    [Fact]
    public async Task Requests_that_do_not_need_the_card_leave_strata_alone()
    {
        var computer = new FakeCardComputer { StrataLoaded = true };
        using HttpClient client = Guarded(computer, computer.Guard(FakeCardComputer.Strata()));
        string root = $"http://{FakeCardComputer.Host}:11434";

        await client.GetAsync($"{root}/api/ps");
        await client.PostAsJsonAsync($"{root}/api/generate", new { model = "m", keep_alive = 0 });
        await client.PostAsJsonAsync($"{root}/api/chat", new { model = "m", messages = Array.Empty<object>(), options = new { num_gpu = 0 } });

        Assert.Equal(0, computer.Count("8080 /v1/unload"));
        Assert.True(computer.StrataLoaded);
    }

    [Theory]
    [InlineData("/api/chat")]
    [InlineData("/api/generate")]
    [InlineData("/api/embed")]
    [InlineData("/v1/chat/completions")]
    public async Task Every_ollama_call_that_loads_a_model_has_strata_unload_first(string path)
    {
        var computer = new FakeCardComputer { StrataLoaded = true };
        using HttpClient client = Guarded(computer, computer.Guard(FakeCardComputer.Strata()));

        await client.PostAsJsonAsync($"http://{FakeCardComputer.Host}:11434{path}", new { model = "m", prompt = "hi", keep_alive = 0 });

        Assert.Equal(1, computer.Count("8080 /v1/unload"));
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task A_fit_measurement_is_not_made_while_strata_keeps_the_card()
    {
        var computer = new FakeCardComputer { StrataLoaded = true, BusyUnloads = int.MaxValue };
        using HttpClient client = Guarded(computer, computer.Guard(FakeCardComputer.Strata()));

        FitPoint point = await new FitProbe(client).MeasureAsync(new Uri($"http://{FakeCardComputer.Host}:11434/"), "m", 4096, CancellationToken.None);

        // A refusal is an error of the measurement, never "the model does not fit".
        Assert.Equal(FitStatus.Error, point.Status);
        Assert.Equal(0, computer.Count(OllamaChatSeen));
    }

    [Fact]
    public async Task A_routing_model_kept_on_the_processor_does_not_unload_strata()
    {
        var computer = new FakeCardComputer { StrataLoaded = true };

        // The fake puts every model on the card, so the check after the answer takes this one off again; Strata is not touched.
        await Client(computer, computer.Guard(FakeCardComputer.Strata()), FakeCardComputer.Ollama(), processorOnly: true).GetResponseAsync(Hello);

        Assert.Equal(0, computer.Count("8080 /v1/unload"));
    }

    [Fact]
    public async Task The_routing_question_on_a_fallback_ollama_beside_strata_meets_the_guard_too()
    {
        var computer = new FakeCardComputer { StrataLoaded = true };
        var config = new FleetConfig(FakeCardComputer.OllamaModel, "conservative", false, [], new Dictionary<string, FleetToolConfig>());
        OllamaNodeConnection connection = FleetRouterBuilder.TriageConnection(config, FakeCardComputer.Ollama() with { Fallback = true }, TimeSpan.FromSeconds(30),
            computer.Guard(FakeCardComputer.Strata()));

        await OllamaNodeClient.Create(connection with { Handler = computer }, NullLogger.Instance).GetResponseAsync(Hello);

        Assert.Equal(1, computer.Count("8080 /v1/unload"));
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task An_ollama_on_another_computer_and_a_fleet_without_strata_never_ask_strata()
    {
        var computer = new FakeCardComputer();

        await Client(computer, computer.Guard(FakeCardComputer.Strata("http://worker-b.example.test:8080/v1")), FakeCardComputer.Ollama()).GetResponseAsync(Hello);
        await Client(computer, computer.Guard(FakeCardComputer.Ollama()), FakeCardComputer.Ollama()).GetResponseAsync(Hello);
        await Client(computer, guard: null, FakeCardComputer.Ollama()).GetResponseAsync(Hello);

        Assert.Equal(3, computer.Count(OllamaChatSeen));
        Assert.DoesNotContain(computer.Seen, seen => seen.StartsWith("8080", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_strata_the_config_no_longer_names_is_still_unloaded_once()
    {
        var computer = new FakeCardComputer { StrataLoaded = true };
        GraphicsCardGuard guard = computer.Guard(FakeCardComputer.Strata());
        guard.UseMachines([FakeCardComputer.Ollama()]);
        IChatClient ollama = Client(computer, guard, FakeCardComputer.Ollama());

        await ollama.GetResponseAsync(Hello);
        await ollama.GetResponseAsync(Hello);

        Assert.Equal(1, computer.Count("8080 /v1/unload"));
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task An_ollama_on_another_port_that_a_machine_uses_is_cleared_before_strata_is_asked()
    {
        var asked = new List<int>();
        var handler = new ReplyHandler(request =>
        {
            asked.Add(request.RequestUri!.Port);
            return TestDoubles.JsonReply("{\"models\":[]}");
        });
        var guard = new GraphicsCardGuard(() => new HttpClient(handler, disposeHandler: false), pause: (_, _) => Task.CompletedTask);
        guard.UseMachines([FakeCardComputer.Strata(), FakeCardComputer.Ollama($"http://{FakeCardComputer.Host}:11500/v1")]);

        using CardLease lease = await guard.ForEngineAsync(new Uri(FakeCardComputer.StrataAddress), CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
        Assert.Equal([11500, 11434], asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_ollama_on_another_computer_that_cannot_be_read_refuses_only_when_a_machine_uses_it(bool used)
    {
        var handler = new ReplyHandler(_ => TestDoubles.JsonReply("{}", HttpStatusCode.InternalServerError));
        var guard = new GraphicsCardGuard(() => new HttpClient(handler, disposeHandler: false), pause: (_, _) => Task.CompletedTask);
        guard.UseMachines(used ? [FakeCardComputer.Strata(), FakeCardComputer.Ollama()] : [FakeCardComputer.Strata()]);

        using CardLease lease = await guard.ForEngineAsync(new Uri(FakeCardComputer.StrataAddress), CancellationToken.None);

        Assert.Equal(!used, lease.Verdict.Clear);
    }

    [Fact]
    public void The_ollama_beside_an_engine_behind_https_is_still_asked_over_http() =>
        Assert.Equal(new Uri($"http://{FakeCardComputer.Host}:11434/"), GraphicsCardGuard.OllamaRootBeside(new Uri($"https://{FakeCardComputer.Host}/v1")));
}
