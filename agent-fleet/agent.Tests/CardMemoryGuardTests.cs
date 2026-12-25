using Microsoft.Extensions.Logging;

namespace AgentFleet.Tests;

/// <summary>
/// Before an engine on this computer loads its model, the memory of the graphics card is read: whatever the other servers say, a card that
/// something else fills refuses the load. An engine whose own model fills the card goes on answering. The card here is a figure in the test.
/// </summary>
[Collection(JunieEnvironment.Collection)]
public sealed class CardMemoryGuardTests : IDisposable
{
    private const int Total = 16376;
    private const int Desktop = 1900;
    private const int Full = 14000;
    private const string LocalStrata = "http://127.0.0.1:8080/v1";
    private const string LocalMagnitude = "http://127.0.0.1:10100/inference/v1";
    private static readonly Uri LocalOllama = new("http://127.0.0.1:11434/");

    private readonly JunieEnvironment _environment = new();
    private readonly FakeCardComputer _computer = new();
    private readonly ManualClock _clock = new();
    private readonly RecordingLogger _log = new();
    private Func<CardMemoryReading> _card = () => Used(Desktop);
    private Action _onPause = () => { };
    private int _reads;
    private int _pauses;
    private int _stops;

    public void Dispose() => _environment.Dispose();

    private static CardMemoryReading Used(int mib) => new(true, new CardMemory(mib, Total));

    private GraphicsCardGuard Guard(params FleetNodeDefinition[] machines)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(_computer, disposeHandler: false), _clock,
            (_, _) =>
            {
                _pauses++;
                _onPause();
                return Task.CompletedTask;
            },
            _ =>
            {
                _stops++;
                _computer.MagnitudeLoaded = false;
                return Task.FromResult(new EngineUnload(EngineUnloadOutcome.Unloaded));
            },
            // As in the backend: the request that is being checked is counted already.
            isServing: address => address.Port == NodeApi.MagnitudePort)
        {
            ReadMemory = _ =>
            {
                _reads++;
                return Task.FromResult(_card());
            }
        };
        guard.UseLogger(_log);
        guard.UseMachines(machines);
        return guard;
    }

    private static async Task<CardVerdict> VerdictAsync(GraphicsCardGuard guard, FleetNodeDefinition engine)
    {
        using CardLease lease = await guard.ForEngineAsync(engine.OpenAiEndpoint, CancellationToken.None);
        return lease.Verdict;
    }

    [Theory]
    [InlineData(Desktop, null, true)]
    [InlineData(Total / 4, null, true)]
    [InlineData((Total / 4) + 1, null, false)]
    [InlineData(6000, 10000, true)]
    [InlineData(Desktop, 15000, false)]
    public async Task A_model_is_loaded_only_when_the_card_has_the_room_the_machine_or_the_general_rule_asks_for(int used, int? needed, bool clear)
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata) with { FreeGraphicsMemoryMiB = needed };
        _card = () => Used(used);

        CardVerdict verdict = await VerdictAsync(Guard(strata), strata);

        Assert.Equal(clear, verdict.Clear);
        if (!clear)
        {
            Assert.Contains($"too little free memory for the model of Strata: {used} of {Total} MiB are in use", verdict.Reason, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(Desktop, true)]
    [InlineData(Total / 4, true)]
    [InlineData((Total / 4) + 1, false)]
    public async Task A_lab_job_gets_the_card_only_when_other_programs_hold_no_more_than_the_general_rule_allows(int used, bool clear)
    {
        _computer.StrataLoaded = true;
        GraphicsCardGuard guard = Guard(FakeCardComputer.Strata(LocalStrata));
        _card = () => Used(_computer.StrataLoaded ? Full : used);

        using CardLease lease = await guard.ForLabJobAsync(LocalOllama, "a model is being taught", CancellationToken.None);

        Assert.Equal(clear, lease.Verdict.Clear);
        Assert.False(_computer.StrataLoaded);
        Assert.Equal(clear, guard.LabJobOn(LocalOllama) is not null);
        if (!clear)
        {
            Assert.Contains($"other programs hold {used} of {Total} MiB", lease.Verdict.Reason, StringComparison.Ordinal);
            Assert.Contains("Close the program", lease.Verdict.Reason, StringComparison.Ordinal);
            Assert.InRange(_pauses, 1, 100);
        }
    }

    [Fact]
    public async Task A_lab_job_waits_for_memory_that_is_still_being_given_back()
    {
        _card = () => Used(_pauses < 3 ? Full : Desktop);

        using CardLease lease = await Guard().ForLabJobAsync(LocalOllama, "a model is being taught", CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
        Assert.Equal(3, _pauses);
    }

    [Fact]
    public async Task A_reading_that_fails_twice_refuses_a_lab_job_and_one_that_fails_once_does_not()
    {
        _card = () => CardMemoryReading.Failed;
        using CardLease failed = await Guard().ForLabJobAsync(LocalOllama, "a model is being taught", CancellationToken.None);
        _pauses = 0;
        _card = () => _pauses == 0 ? CardMemoryReading.Failed : Used(Desktop);
        using CardLease once = await Guard().ForLabJobAsync(LocalOllama, "a model is being taught", CancellationToken.None);

        Assert.False(failed.Verdict.Clear);
        Assert.Contains("could not be read", failed.Verdict.Reason, StringComparison.Ordinal);
        Assert.True(once.Verdict.Clear);
    }

    [Fact]
    public async Task A_desktop_on_a_small_card_does_not_keep_an_engine_off_it()
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        _card = () => new CardMemoryReading(true, new CardMemory(1500, 4096));

        Assert.True((await VerdictAsync(Guard(strata), strata)).Clear);
    }

    [Fact]
    public async Task Memory_that_is_still_being_given_back_is_waited_for()
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        _card = () => Used(_pauses < 3 ? Full : Desktop);

        Assert.True((await VerdictAsync(Guard(strata), strata)).Clear);
        Assert.Equal(3, _pauses);
    }

    [Fact]
    public async Task After_a_refusal_the_next_request_does_not_wait_again_and_a_later_one_does()
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        GraphicsCardGuard guard = Guard(strata);
        _card = () => Used(Full);
        Assert.False((await VerdictAsync(guard, strata)).Clear);
        Assert.True(_pauses > 0);

        _pauses = 0;
        Assert.False((await VerdictAsync(guard, strata)).Clear);
        Assert.Equal(0, _pauses);

        _clock.Advance(TimeSpan.FromSeconds(11));
        _card = () => Used(_pauses < 3 ? Full : Desktop);
        Assert.True((await VerdictAsync(guard, strata)).Clear);
    }

    [Fact]
    public async Task A_reading_that_fails_twice_refuses_the_load_and_one_that_fails_once_does_not()
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        _card = () => CardMemoryReading.Failed;

        CardVerdict failed = await VerdictAsync(Guard(strata), strata);
        _pauses = 0;
        _card = () => _pauses == 0 ? CardMemoryReading.Failed : Used(Desktop);
        CardVerdict once = await VerdictAsync(Guard(strata), strata);

        Assert.False(failed.Clear);
        Assert.Contains("could not be read", failed.Reason, StringComparison.Ordinal);
        Assert.True(once.Clear);
    }

    [Fact]
    public async Task Without_an_nvidia_card_the_engine_is_let_through()
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        _card = () => CardMemoryReading.NoCard;

        Assert.True((await VerdictAsync(Guard(strata), strata)).Clear);
        Assert.Equal(0, _pauses);
    }

    [Fact]
    public async Task The_card_of_this_computer_says_nothing_about_an_engine_on_another_one()
    {
        _card = () => Used(Full);

        Assert.True((await VerdictAsync(Guard(FakeCardComputer.Strata()), FakeCardComputer.Strata())).Clear);
        Assert.Equal(0, _reads);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task An_engine_that_says_its_own_model_is_loaded_is_let_through_on_a_full_card(int inFlight)
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        _computer.Status = FakeCardComputer.StatusJson(loaded: true, inFlight);
        _card = () => Used(Full);

        Assert.True((await VerdictAsync(Guard(strata), strata)).Clear);
        Assert.Equal(0, _pauses);
    }

    [Fact]
    public async Task An_engine_whose_status_cannot_be_read_is_asked_to_unload_and_one_that_is_busy_holds_its_own_model()
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        _computer.Status = "{}";
        _computer.BusyUnloads = 1;
        _card = () => Used(Full);

        Assert.True((await VerdictAsync(Guard(strata), strata)).Clear);
        Assert.Equal(1, _computer.Count("8080 /v1/unload"));
    }

    [Fact]
    public async Task Requests_to_an_engine_that_does_not_say_what_it_holds_go_on_while_its_model_fills_the_card()
    {
        FleetNodeDefinition magnitude = FakeCardComputer.Magnitude(LocalMagnitude);
        GraphicsCardGuard guard = Guard(magnitude);

        Assert.True((await VerdictAsync(guard, magnitude)).Clear);
        _card = () => Used(Full);
        for (int request = 0; request < 3; request++)
        {
            _clock.Advance(TimeSpan.FromMinutes(50));
            Assert.True((await VerdictAsync(guard, magnitude)).Clear);
        }

        Assert.Equal(0, _stops);
    }

    [Fact]
    public async Task Side_by_side_requests_to_one_engine_do_not_read_the_card_again()
    {
        FleetNodeDefinition magnitude = FakeCardComputer.Magnitude(LocalMagnitude);
        GraphicsCardGuard guard = Guard(magnitude);
        using CardLease first = await guard.ForEngineAsync(magnitude.OpenAiEndpoint, CancellationToken.None);
        int reads = _reads;
        _card = () => Used(Full);

        Assert.True((await VerdictAsync(guard, magnitude)).Clear);
        Assert.Equal(reads, _reads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task On_a_full_card_an_engine_that_does_not_say_gives_its_own_model_back_once_and_what_is_left_decides(bool ownModel)
    {
        FleetNodeDefinition magnitude = FakeCardComputer.Magnitude(LocalMagnitude);
        _computer.MagnitudeLoaded = ownModel;
        _card = () => Used(_computer.MagnitudeLoaded || !ownModel ? Full : Desktop);

        CardVerdict verdict = await VerdictAsync(Guard(magnitude), magnitude);

        Assert.Equal(ownModel, verdict.Clear);
        Assert.Equal(1, _stops);
    }

    [Fact]
    public async Task An_engine_that_was_turned_off_after_a_save_needs_room_again()
    {
        FleetNodeDefinition magnitude = FakeCardComputer.Magnitude(LocalMagnitude);
        GraphicsCardGuard guard = Guard(magnitude);
        await VerdictAsync(guard, magnitude);
        _card = () => Used(Full);
        Assert.True((await VerdictAsync(guard, magnitude)).Clear);

        guard.ForgetModelAt(new Uri("http://127.0.0.1:10100/"));

        Assert.False((await VerdictAsync(guard, magnitude)).Clear);
    }

    [Fact]
    public async Task An_engine_that_was_asked_off_the_card_is_checked_again_when_it_comes_back()
    {
        FleetNodeDefinition magnitude = FakeCardComputer.Magnitude(LocalMagnitude);
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        GraphicsCardGuard guard = Guard(magnitude, strata);
        await VerdictAsync(guard, magnitude);
        // Strata cannot have the card while the fleet's own request to Magnitude is counted, so a lab job is the one that takes it.
        _computer.MagnitudeDown = System.Net.Sockets.SocketError.ConnectionRefused;
        (await guard.ForLabJobAsync(new Uri("http://127.0.0.1:11434/"), "a job", CancellationToken.None)).Dispose();
        _computer.MagnitudeDown = null;
        _card = () => Used(Full);

        Assert.False((await VerdictAsync(guard, magnitude)).Clear);
    }

    [Fact]
    public async Task Each_switch_is_logged_once_with_the_memory_and_an_ordinary_request_is_not_logged()
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        FleetNodeDefinition junie = FakeCardComputer.Junie("http://127.0.0.1:19239/v1");
        _computer.JunieLoaded = true;
        _card = () => Used(_computer.JunieLoaded ? Full : Desktop);
        GraphicsCardGuard guard = Guard(junie, strata);

        await VerdictAsync(guard, strata);
        await VerdictAsync(guard, strata);
        await VerdictAsync(guard, junie);

        Assert.Equal(
        [
            (LogLevel.Information, "Graphics card of this computer for: Strata. Unloaded: the model of Junie Local. Memory in use before: 14000 of 16376 MiB, " +
                                   "after: 1900 of 16376 MiB. Result: it may use the card."),
            (LogLevel.Information, "Graphics card of this computer for: Junie Local. Unloaded: nothing. Memory in use before: 1900 of 16376 MiB, " +
                                   "after: 1900 of 16376 MiB. Result: it may use the card.")
        ], _log.Entries);
    }

    [Fact]
    public async Task A_switch_that_unloaded_a_model_and_was_refused_is_logged_as_refused()
    {
        FleetNodeDefinition strata = FakeCardComputer.Strata(LocalStrata);
        _computer.OllamaLoaded = true;
        _card = () => Used(Full);

        Assert.False((await VerdictAsync(Guard(strata), strata)).Clear);

        Assert.Contains($"Unloaded: {FakeCardComputer.OllamaModel}.", Assert.Single(_log.Messages), StringComparison.Ordinal);
        Assert.EndsWith("Result: refused.", _log.Messages[0], StringComparison.Ordinal);
    }
}
