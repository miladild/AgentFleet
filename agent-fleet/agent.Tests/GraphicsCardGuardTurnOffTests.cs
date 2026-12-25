namespace AgentFleet.Tests;

/// <summary>
/// Turning an engine off through the graphics-card guard: not while a request to it is on its way, with no new request let through until
/// the unload has ended, not while a model lab job has the card, and with everything let go of afterwards, also when the unload fails.
/// </summary>
public sealed class GraphicsCardGuardTurnOffTests
{
    private static readonly Uri Junie = new(FakeCardComputer.JunieAddress);
    private static readonly Uri Ollama = new(FakeCardComputer.OllamaMachine);

    private int _unloads;

    private Task<string?> TurnOffAsync(GraphicsCardGuard guard, Uri server) =>
        guard.TurnOffAsync(server, server == Ollama, () =>
        {
            _unloads++;
            return Task.CompletedTask;
        }, CancellationToken.None);

    private static Task<CardLease> AskAsync(GraphicsCardGuard guard, Uri server) =>
        server == Ollama ? guard.ForOllamaAsync(server, CancellationToken.None) : guard.ForEngineAsync(server, CancellationToken.None);

    // With no engine known beside it, an Ollama request is let through without a check.
    private static GraphicsCardGuard Guard(bool engineKnown) =>
        engineKnown ? new FakeCardComputer().Guard(FakeCardComputer.Junie()) : new FakeCardComputer().Guard();

    public static TheoryData<bool, bool> Servers => new() { { false, true }, { true, true }, { true, false } };

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task A_server_with_a_request_on_its_way_is_not_turned_off_until_the_request_is_answered(bool ollama, bool engineKnown)
    {
        Uri server = ollama ? Ollama : Junie;
        GraphicsCardGuard guard = Guard(engineKnown);

        using (CardLease request = await AskAsync(guard, server))
        {
            Assert.True(request.Verdict.Clear);
            Assert.Equal("the fleet is sending it a request right now", await TurnOffAsync(guard, server));
            Assert.Equal(0, _unloads);
        }

        Assert.Null(await TurnOffAsync(guard, server));
        Assert.Equal(1, _unloads);
    }

    [Theory]
    [MemberData(nameof(Servers))]
    public async Task No_request_is_let_through_while_the_server_is_being_turned_off(bool ollama, bool engineKnown)
    {
        Uri server = ollama ? Ollama : Junie;
        GraphicsCardGuard guard = Guard(engineKnown);
        var unloading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<string?> turnOff = guard.TurnOffAsync(server, ollama, () => unloading.Task, CancellationToken.None);
        Task<CardLease> request = AskAsync(guard, server);
        Assert.False(request.IsCompleted);

        unloading.SetResult();
        Assert.Null(await turnOff);
        using CardLease lease = await request;
        Assert.True(lease.Verdict.Clear);
    }

    [Fact]
    public async Task A_request_to_another_server_on_the_computer_does_not_keep_an_engine_on()
    {
        GraphicsCardGuard guard = Guard(engineKnown: true);
        using CardLease request = await AskAsync(guard, Ollama);

        Assert.Null(await TurnOffAsync(guard, Junie));
        Assert.Equal(1, _unloads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task While_a_lab_job_has_the_card_nothing_is_turned_off_and_the_job_keeps_the_card(bool ollama)
    {
        Uri server = ollama ? Ollama : Junie;
        GraphicsCardGuard guard = Guard(engineKnown: true);

        using (CardLease job = await guard.ForLabJobAsync(Ollama, "a model is being taught", CancellationToken.None))
        {
            Assert.True(job.Verdict.Clear);
            Assert.Equal("the graphics card is in use: a model is being taught", await TurnOffAsync(guard, server));
            Assert.Equal("a model is being taught", guard.LabJobOn(server));
        }

        Assert.Null(await TurnOffAsync(guard, server));
    }

    [Fact]
    public async Task While_another_fleet_process_has_the_card_nothing_is_turned_off_and_it_gets_no_card_during_a_turn_off()
    {
        using var folder = new ScratchFolder("fleet-card-turn-off-");
        CardLockFile mine = new(folder.Combine("card.lock")), other = new(folder.Combine("card.lock"));
        var guard = new GraphicsCardGuard(() => throw new InvalidOperationException("Nothing is asked."), cardLock: mine);
        var engine = new Uri("http://127.0.0.1:19239/v1");

        using (other.TryTake(alone: true))
        {
            Assert.Equal("another copy of the fleet's backend on the same computer is using the graphics card", await TurnOffAsync(guard, engine));
            Assert.Equal(0, _unloads);
        }

        Assert.Null(await guard.TurnOffAsync(engine, isOllama: false, () =>
        {
            Assert.Null(other.TryTake(alone: true));
            return Task.CompletedTask;
        }, CancellationToken.None));
        using CardLockHold? afterwards = other.TryTake(alone: true);
        Assert.NotNull(afterwards);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unload_that_fails_lets_go_of_the_computer(bool ollama)
    {
        Uri server = ollama ? Ollama : Junie;
        GraphicsCardGuard guard = Guard(engineKnown: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            guard.TurnOffAsync(server, ollama, () => throw new InvalidOperationException("broken"), CancellationToken.None));

        Assert.Null(guard.LabJobOn(server));
        using CardLease request = await AskAsync(guard, server);
        Assert.True(request.Verdict.Clear);
    }
}
