using System.ClientModel;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// Two one-model engines on one computer never hold the graphics card together. Before a request to one goes out, every other one the fleet
/// uses, or used until a save, is asked to unload; only a clear yes, or an engine that is not running, lets the request go. Requests to one
/// engine still run side by side, and an engine that is alone on its computer costs no extra call. Nothing here reaches a real server.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class EngineCardGuardTests : IDisposable
{
    private static readonly ChatMessage[] Hello = [new(ChatRole.User, "hello")];
    private static readonly Uri Strata = new(FakeCardComputer.StrataAddress);
    private static readonly Uri Junie = new(FakeCardComputer.JunieAddress);
    private const string StrataChat = "8080 /v1/chat/completions";
    private const string StrataUnload = "8080 /v1/unload";
    private const string JunieUnload = "19239 /v1/unload";
    private const string LocalMagnitude = "http://127.0.0.1:10100/inference/v1";
    private const string LocalStrata = "http://127.0.0.1:8080/v1";

    private readonly JunieEnvironment _environment = new();

    public void Dispose() => _environment.Dispose();

    private static Task<ChatResponse> AskAsync(FakeCardComputer computer, GraphicsCardGuard guard, FleetNodeDefinition node) =>
        OllamaNodeClient.Create(
            new OllamaNodeConnection(node.OpenAiEndpoint, node.Model, node.Api, 8192, TimeSpan.FromSeconds(30), Handler: computer, CardGuard: guard),
            NullLogger.Instance).GetResponseAsync(Hello);

    private static async Task<CardVerdict> VerdictAsync(GraphicsCardGuard guard, Uri engine)
    {
        using CardLease lease = await guard.ForEngineAsync(engine, CancellationToken.None);
        return lease.Verdict;
    }

    // A guard with a Magnitude and a Strata on this computer, and the program that stops Magnitude's model replaced.
    private static GraphicsCardGuard LocalGuard(FakeCardComputer computer, Func<EngineUnload> stop, bool serving = false)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(computer, disposeHandler: false), pause: (_, _) => Task.CompletedTask,
            stopMagnitude: _ => Task.FromResult(stop()), isServing: _ => serving);
        guard.UseMachines([FakeCardComputer.Magnitude(LocalMagnitude), FakeCardComputer.Strata(LocalStrata)]);
        return guard;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Requests_that_take_turns_between_junie_and_strata_never_have_both_on_the_card(bool junieFirst)
    {
        var computer = new FakeCardComputer();
        FleetNodeDefinition[] machines = junieFirst
            ? [FakeCardComputer.Junie(), FakeCardComputer.Strata()]
            : [FakeCardComputer.Strata(), FakeCardComputer.Junie()];
        GraphicsCardGuard guard = computer.Guard(machines);

        for (int turn = 0; turn < 4; turn++)
        {
            await AskAsync(computer, guard, machines[turn % 2]);
            bool junie = machines[turn % 2].IsJunie;
            Assert.Equal((junie, !junie), (computer.JunieLoaded, computer.StrataLoaded));
        }

        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task What_was_unloaded_is_named_for_the_log()
    {
        var computer = new FakeCardComputer { JunieLoaded = true };

        CardVerdict verdict = await VerdictAsync(computer.Guard(FakeCardComputer.Junie(), FakeCardComputer.Strata()), Strata);

        Assert.True(verdict.Clear);
        Assert.Equal(["the model of Junie Local"], verdict.Unloaded);
    }

    [Fact]
    public async Task A_busy_engine_is_waited_for()
    {
        var computer = new FakeCardComputer { JunieLoaded = true, JunieBusyUnloads = 3 };

        await AskAsync(computer, computer.Guard(FakeCardComputer.Junie(), FakeCardComputer.Strata()), FakeCardComputer.Strata());

        Assert.Equal(4, computer.Count(JunieUnload));
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task An_engine_that_stays_busy_refuses_the_request_as_a_failure_a_step_waits_out()
    {
        var computer = new FakeCardComputer { JunieLoaded = true, JunieBusyUnloads = int.MaxValue };

        ClientResultException refused = await Assert.ThrowsAsync<ClientResultException>(
            () => AskAsync(computer, computer.Guard(FakeCardComputer.Junie(), FakeCardComputer.Strata()), FakeCardComputer.Strata()));

        Assert.Equal(409, refused.Status);
        Assert.Contains("Junie Local on the same computer", refused.Message, StringComparison.Ordinal);
        Assert.True(MachineAssignment.IsTransient(refused));
        Assert.Equal(0, computer.Count(StrataChat));
    }

    public static TheoryData<string, HttpStatusCode, string> AnswersThatAreNotAYes => new()
    {
        { "{\"status\":\"something_else\"}", HttpStatusCode.OK, "did not confirm" },
        { "{}", HttpStatusCode.OK, "did not confirm" },
        { "[]", HttpStatusCode.OK, "did not confirm" },
        { "not json", HttpStatusCode.OK, "did not confirm" },
        { "{}", HttpStatusCode.Unauthorized, NodeApi.JunieKeyVariable },
        { "{}", HttpStatusCode.ServiceUnavailable, "HTTP 503" }
    };

    [Theory]
    [MemberData(nameof(AnswersThatAreNotAYes))]
    public async Task Any_answer_but_a_clear_yes_refuses_the_request_with_the_reason(string body, HttpStatusCode status, string reason)
    {
        var computer = new FakeCardComputer { JunieLoaded = true, JunieUnloadReply = () => TestDoubles.JsonReply(body, status) };

        CardVerdict verdict = await VerdictAsync(computer.Guard(FakeCardComputer.Junie(), FakeCardComputer.Strata()), Strata);

        Assert.False(verdict.Clear);
        Assert.Contains(reason, verdict.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(FakeCardComputer.Host, verdict.Reason, StringComparison.Ordinal);
        Assert.Equal(1, computer.Count(JunieUnload));
    }

    [Theory]
    [InlineData(SocketError.ConnectionRefused, true)]
    [InlineData(SocketError.TimedOut, false)]
    [InlineData(SocketError.HostUnreachable, false)]
    public async Task Only_a_refused_connection_counts_as_an_engine_that_is_not_running(SocketError error, bool clear)
    {
        var computer = new FakeCardComputer { JunieDown = error, StrataDown = error, MagnitudeDown = error };

        Assert.Equal(clear, (await VerdictAsync(computer.Guard(FakeCardComputer.Junie(), FakeCardComputer.Strata()), Strata)).Clear);
        Assert.Equal(clear, (await VerdictAsync(computer.Guard(FakeCardComputer.Junie(), FakeCardComputer.Strata()), Junie)).Clear);
        Assert.Equal(clear, (await VerdictAsync(computer.Guard(FakeCardComputer.Magnitude(), FakeCardComputer.Strata()), Strata)).Clear);
    }

    [Fact]
    public async Task A_junie_that_is_still_loading_after_its_start_is_waited_for_although_it_says_no_model_is_loaded()
    {
        var computer = new FakeCardComputer();
        computer.JunieStatus.Enqueue(FakeJunieGateway.Loading);
        computer.JunieStatus.Enqueue(FakeJunieGateway.Unloaded);

        CardVerdict verdict = await VerdictAsync(computer.Guard(FakeCardComputer.Junie(), FakeCardComputer.Strata()), Strata);

        Assert.True(verdict.Clear);
        Assert.Equal(2, computer.Count(JunieUnload));
    }

    // A Junie Local that says no model is loaded and then never answers for its status.
    private sealed class SilentStatus : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/v1/status")
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return TestDoubles.JsonReply("{\"status\":\"no_model_loaded\"}");
        }
    }

    [Fact]
    public async Task A_junie_whose_status_does_not_answer_in_time_refuses_the_request()
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(new SilentStatus()), pause: (_, _) => Task.CompletedTask);
        guard.UseMachines([FakeCardComputer.Junie(), FakeCardComputer.Strata()]);

        Assert.False((await VerdictAsync(guard, Strata)).Clear);
    }

    [Fact]
    public async Task An_engine_the_config_no_longer_names_is_asked_until_it_has_unloaded_and_again_after_a_late_request_to_it()
    {
        var computer = new FakeCardComputer { JunieLoaded = true };
        GraphicsCardGuard guard = computer.Guard(FakeCardComputer.Junie());
        guard.UseMachines([FakeCardComputer.Strata()]);

        await AskAsync(computer, guard, FakeCardComputer.Strata());
        await AskAsync(computer, guard, FakeCardComputer.Strata());
        Assert.Equal(1, computer.Count(JunieUnload));

        // Work that began before the save still has a client for the engine that was taken out.
        await AskAsync(computer, guard, FakeCardComputer.Junie());
        await AskAsync(computer, guard, FakeCardComputer.Strata());

        Assert.Equal(2, computer.Count(JunieUnload));
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task A_request_to_one_engine_is_not_let_through_while_another_ones_answer_is_awaited()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = computer.Guard(FakeCardComputer.Junie(), FakeCardComputer.Strata());
        using CardLease junie = await guard.ForEngineAsync(Junie, CancellationToken.None);

        CardVerdict during = await VerdictAsync(guard, Strata);
        junie.Dispose();
        CardVerdict after = await VerdictAsync(guard, Strata);

        Assert.False(during.Clear);
        Assert.Contains("an answer from Junie Local", during.Reason, StringComparison.Ordinal);
        Assert.True(after.Clear);
        Assert.Equal(1, computer.Count(JunieUnload));
    }

    [Fact]
    public async Task Requests_to_the_same_engine_run_side_by_side()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = computer.Guard(FakeCardComputer.Junie(), FakeCardComputer.Strata());
        var bothSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int open = 0;
        computer.DuringEngineChat = async _ =>
        {
            if (Interlocked.Increment(ref open) == 2)
            {
                bothSent.SetResult();
            }

            await bothSent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        };

        await Task.WhenAll(AskAsync(computer, guard, FakeCardComputer.Strata()), AskAsync(computer, guard, FakeCardComputer.Strata()));

        Assert.Equal(2, computer.Count(StrataChat));
    }

    [Theory]
    [InlineData(NodeApi.Strata)]
    [InlineData(NodeApi.Junie)]
    [InlineData(NodeApi.Magnitude)]
    public async Task An_engine_alone_on_its_computer_costs_no_extra_call(string api)
    {
        var computer = new FakeCardComputer();
        FleetNodeDefinition engine = api == NodeApi.Strata ? FakeCardComputer.Strata() : api == NodeApi.Junie ? FakeCardComputer.Junie() : FakeCardComputer.Magnitude();
        FleetNodeDefinition elsewhere = FakeCardComputer.Strata("http://worker-b.example.test:8081/v1");

        await VerdictAsync(computer.Guard(engine, engine with { Name = "second" }, elsewhere), engine.OpenAiEndpoint);

        Assert.Equal(["11434 /api/ps"], computer.Seen);
    }

    [Fact]
    public async Task One_engine_under_two_names_of_this_computer_is_not_asked_to_unload_for_itself()
    {
        var computer = new FakeCardComputer();
        GraphicsCardGuard guard = computer.Guard(FakeCardComputer.Strata(LocalStrata), FakeCardComputer.Strata("http://localhost:8080/v1"));

        Assert.True((await VerdictAsync(guard, new Uri(LocalStrata))).Clear);

        Assert.Equal(0, computer.Count(StrataUnload));
    }

    [Fact]
    public async Task A_magnitude_on_this_computer_is_stopped_with_its_program()
    {
        var computer = new FakeCardComputer { MagnitudeLoaded = true };
        GraphicsCardGuard guard = LocalGuard(computer, () =>
        {
            computer.MagnitudeLoaded = false;
            return new EngineUnload(EngineUnloadOutcome.Unloaded);
        });

        await AskAsync(computer, guard, FakeCardComputer.Strata(LocalStrata));

        Assert.True(computer.StrataLoaded);
        Assert.False(computer.BothOnCard);
    }

    [Fact]
    public async Task A_magnitude_that_is_answering_the_fleet_is_not_stopped()
    {
        int stops = 0;
        GraphicsCardGuard guard = LocalGuard(new FakeCardComputer { MagnitudeLoaded = true }, () =>
        {
            stops++;
            return new EngineUnload(EngineUnloadOutcome.Unloaded);
        }, serving: true);

        CardVerdict verdict = await VerdictAsync(guard, new Uri(LocalStrata));

        Assert.False(verdict.Clear);
        Assert.Equal(0, stops);
    }

    [Fact]
    public async Task A_magnitude_whose_program_fails_refuses_the_request()
    {
        GraphicsCardGuard guard = LocalGuard(new FakeCardComputer(), () => EngineUnload.Failed("it answered service_unavailable"));

        CardVerdict verdict = await VerdictAsync(guard, new Uri(LocalStrata));

        Assert.False(verdict.Clear);
        Assert.Contains("Magnitude on the same computer could not be asked off the graphics card: it answered service_unavailable.", verdict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_magnitude_on_another_computer_cannot_be_asked_so_the_request_is_refused_in_plain_words()
    {
        var computer = new FakeCardComputer();
        int stops = 0;
        var guard = new GraphicsCardGuard(() => new HttpClient(computer, disposeHandler: false), pause: (_, _) => Task.CompletedTask,
            stopMagnitude: _ => Task.FromResult(new EngineUnload(stops++ == 0 ? EngineUnloadOutcome.Unloaded : EngineUnloadOutcome.NothingLoaded)));
        guard.UseMachines([FakeCardComputer.Magnitude(), FakeCardComputer.Strata()]);

        CardVerdict verdict = await VerdictAsync(guard, Strata);

        Assert.False(verdict.Clear);
        Assert.Contains("the fleet can stop its model only on the computer the fleet's backend runs on", verdict.Reason, StringComparison.Ordinal);
        Assert.Equal(0, stops);
    }
}
