using System.Net.Sockets;

namespace AgentFleet.Tests;

/// <summary>
/// The note on disk that keeps the graphics card for an engine that was still starting when the backend stopped. Two files on the same
/// path, each with a guard of its own, act like the backend before and after a restart. Everything runs in a scratch folder against a
/// made-up computer and a clock that is moved by hand.
/// </summary>
public sealed class CardReservationTests : IDisposable
{
    private static readonly Uri Junie = new("http://127.0.0.1:19239/v1");
    private static readonly Uri Strata = new("http://127.0.0.1:8080/v1");
    private static readonly Uri Ollama = new("http://127.0.0.1:11434/");

    private readonly ScratchFolder _folder = new("fleet-card-reservation-");
    private readonly ManualClock _clock = new();
    private readonly RecordingLogger _logger = new();
    private readonly FakeCardComputer _computer = new() { JunieDown = SocketError.ConnectionRefused };

    public void Dispose() => _folder.Dispose();

    private string FilePath => _folder.Combine("card.starting.json");

    private CardReservationFile NewFile() => new(FilePath, _clock) { Logger = _logger };

    // The guard of one backend process. Without machines it knows of no engine at all.
    private GraphicsCardGuard NewProcess(params FleetNodeDefinition[] machines)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(_computer, disposeHandler: false), _clock, (_, _) => Task.CompletedTask,
            cardLock: new CardLockFile(_folder.Combine("card.lock"))) { Reservations = NewFile() };
        guard.UseMachines(machines);
        return guard;
    }

    private GraphicsCardGuard NewProcessWithEngines() =>
        NewProcess(FakeCardComputer.Junie(Junie.OriginalString), FakeCardComputer.Strata(Strata.OriginalString));

    private void JunieWasStarting() => NewFile().Write(NodeApi.Junie, Junie.Port);

    private static async Task<CardVerdict> AskAsync(GraphicsCardGuard guard, string server)
    {
        using CardLease lease = await (server switch
        {
            "ollama" => guard.ForOllamaAsync(Ollama, CancellationToken.None),
            "lab" => guard.ForLabJobAsync(Ollama, "a model is being taught", CancellationToken.None),
            "junie" => guard.ForEngineAsync(Junie, CancellationToken.None),
            _ => guard.ForEngineAsync(Strata, CancellationToken.None)
        });
        return lease.Verdict;
    }

    [Theory]
    [InlineData("strata", true)]
    [InlineData("ollama", true)]
    [InlineData("ollama", false)]
    [InlineData("lab", true)]
    [InlineData("lab", false)]
    public async Task After_a_restart_the_card_stays_kept_for_the_engine_that_was_starting(string server, bool enginesKnown)
    {
        JunieWasStarting();
        GraphicsCardGuard guard = enginesKnown ? NewProcessWithEngines() : NewProcess();

        CardVerdict verdict = await AskAsync(guard, server);

        Assert.False(verdict.Clear);
        Assert.Contains("Junie Local on port 19239", verdict.Reason, StringComparison.Ordinal);
        Assert.Contains("restarted", verdict.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(_folder.Path, verdict.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain("127.0.0.1", verdict.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_ready_check_of_the_model_lab_says_that_an_engine_is_still_starting()
    {
        JunieWasStarting();

        CardOutlook outlook = await NewProcess().LookForLabJobAsync(Ollama, CancellationToken.None);

        Assert.False(outlook.Clear);
        Assert.Contains("Junie Local on port 19239", outlook.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Requests_to_the_engine_that_is_starting_pass_and_leave_the_card_kept_for_it()
    {
        JunieWasStarting();
        GraphicsCardGuard guard = NewProcessWithEngines();

        Assert.True((await AskAsync(guard, "junie")).Clear);
        Assert.False((await AskAsync(guard, "strata")).Clear);
    }

    [Fact]
    public async Task An_engine_on_another_computer_is_not_held_up()
    {
        JunieWasStarting();

        using CardLease lease = await NewProcess(FakeCardComputer.Strata()).ForEngineAsync(new Uri(FakeCardComputer.StrataAddress), CancellationToken.None);

        Assert.True(lease.Verdict.Clear);
    }

    [Fact]
    public async Task Once_the_engine_answers_the_card_is_no_longer_kept_and_the_engine_is_asked_to_unload_like_any_other()
    {
        JunieWasStarting();
        GraphicsCardGuard guard = NewProcessWithEngines();
        Assert.False((await AskAsync(guard, "strata")).Clear);
        Assert.Equal(0, _computer.Count("19239 /v1/unload"));

        _computer.JunieDown = null;
        _computer.JunieLoaded = true;
        CardVerdict verdict = await AskAsync(guard, "strata");

        Assert.True(verdict.Clear);
        Assert.False(_computer.JunieLoaded);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public async Task An_engine_that_never_answers_keeps_the_card_only_for_the_longest_time_a_start_can_take()
    {
        JunieWasStarting();
        GraphicsCardGuard guard = NewProcess();

        _clock.Advance(CardReservationFile.Longest - TimeSpan.FromSeconds(1));
        Assert.False((await AskAsync(guard, "ollama")).Clear);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True((await AskAsync(guard, "ollama")).Clear);
    }

    [Fact]
    public void A_clock_that_is_set_back_does_not_make_the_time_longer()
    {
        JunieWasStarting();
        CardReservationFile file = NewFile();
        Assert.NotNull(file.Find());

        _clock.Advance(TimeSpan.FromMinutes(3));
        _clock.SetUtcNow(_clock.GetUtcNow() - TimeSpan.FromMinutes(3));
        Assert.NotNull(file.Find());

        _clock.Advance(CardReservationFile.Longest - TimeSpan.FromMinutes(3));
        Assert.Null(file.Find());
    }

    [Fact]
    public void A_time_further_ahead_than_a_start_can_take_does_not_count_and_does_not_come_back()
    {
        JunieWasStarting();
        _clock.SetUtcNow(_clock.GetUtcNow() - TimeSpan.FromHours(1));
        CardReservationFile file = NewFile();

        Assert.Null(file.Find());
        _clock.Advance(TimeSpan.FromHours(1));
        Assert.Null(file.Find());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"Kind\":\"junie\",")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"Kind\":null,\"Port\":19239,\"Until\":\"2026-10-14T09:01:00+00:00\"}")]
    [InlineData("{\"Kind\":\"something else\",\"Port\":19239,\"Until\":\"2026-10-14T09:01:00+00:00\"}")]
    [InlineData("{\"Kind\":\"ollama\",\"Port\":19239,\"Until\":\"2026-10-14T09:01:00+00:00\"}")]
    [InlineData("{\"Kind\":\"junie\",\"Port\":0,\"Until\":\"2026-10-14T09:01:00+00:00\"}")]
    [InlineData("{\"Kind\":\"junie\",\"Port\":70000,\"Until\":\"2026-10-14T09:01:00+00:00\"}")]
    [InlineData("{\"Kind\":\"junie\",\"Port\":19239,\"Until\":\"soon\"}")]
    public async Task A_file_that_says_nothing_usable_does_not_keep_the_card(string text)
    {
        // The same file with nothing wrong in it does count, so it is the fault that makes the difference.
        _folder.WriteFile("card.starting.json", "{\"Kind\":\"junie\",\"Port\":19239,\"Until\":\"2026-10-14T09:01:00+00:00\"}");
        Assert.NotNull(NewFile().Find());

        _folder.WriteFile("card.starting.json", text);

        Assert.True((await AskAsync(NewProcess(), "ollama")).Clear);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_does_not_keep_the_card_and_is_logged_once()
    {
        JunieWasStarting();
        using var held = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
        GraphicsCardGuard guard = NewProcess();

        Assert.True((await AskAsync(guard, "ollama")).Clear);
        Assert.True((await AskAsync(guard, "ollama")).Clear);

        Assert.DoesNotContain(_folder.Path, Assert.Single(_logger.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_holds_only_the_kind_the_port_and_the_time()
    {
        JunieWasStarting();

        Assert.Equal("{\"Kind\":\"junie\",\"Port\":19239,\"Until\":\"2026-10-14T09:05:30+00:00\"}", File.ReadAllText(FilePath));
    }

    [Fact]
    public void A_process_does_not_count_its_own_and_the_end_of_one_start_leaves_a_later_one_alone()
    {
        CardReservationFile mine = NewFile();
        CardReservation first = mine.Write(NodeApi.Junie, Junie.Port)!;
        Assert.Null(mine.Find());

        // A second start is allowed five minutes after the first, whose wait for a late answer can still be going on.
        _clock.Advance(TimeSpan.FromMinutes(5));
        CardReservation second = mine.Write(NodeApi.Junie, Junie.Port)!;
        mine.End(first);
        Assert.Null(mine.Find());
        Assert.NotNull(NewFile().Find());

        mine.End(second);
        Assert.Null(NewFile().Find());
        Assert.Empty(Directory.GetFiles(_folder.Path));
    }

    [Fact]
    public async Task Without_a_reservation_no_engine_is_asked_anything_for_it()
    {
        Assert.True((await AskAsync(NewProcess(), "ollama")).Clear);

        Assert.Empty(_computer.Seen);
    }
}
