namespace AgentFleet.Tests;

/// <summary>
/// The lock that keeps two fleet processes on one computer off the graphics card at the same time. Two locks on the same file, and two
/// guards that have them, act like two processes: the system refuses the second open in the same way. Nothing here reaches a real server.
/// </summary>
public sealed class CardLockFileTests : IDisposable
{
    private const string Holder = "a model is being taught on the same computer";
    private static readonly Uri Junie = new("http://127.0.0.1:19239/v1");
    private static readonly Uri Strata = new("http://127.0.0.1:8080/v1");
    private static readonly Uri Magnitude = new("http://127.0.0.1:10100/inference/v1");
    private static readonly Uri Ollama = new("http://127.0.0.1:11434/");
    private static readonly FleetNodeDefinition[] TwoEngines =
        [FakeCardComputer.Junie(Junie.OriginalString), FakeCardComputer.Strata(Strata.OriginalString)];

    private readonly ScratchFolder _folder = new("fleet-card-lock-");
    private readonly FakeCardComputer _computer = new();
    private int _pauses;

    public void Dispose() => _folder.Dispose();

    private CardLockFile NewLock() => new(_folder.Combine("card.lock"));

    // A guard as one backend process has it. Its waits take no time; what happens during one can be given.
    private GraphicsCardGuard NewProcess(FleetNodeDefinition[] machines, CardLockFile? cardLock = null, Func<Task>? duringPause = null,
        Func<Uri, bool>? isServing = null)
    {
        var guard = new GraphicsCardGuard(() => new HttpClient(_computer, disposeHandler: false), pause: (_, _) =>
        {
            Interlocked.Increment(ref _pauses);
            return duringPause?.Invoke() ?? Task.CompletedTask;
        }, isServing: isServing, cardLock: cardLock ?? NewLock());
        guard.UseMachines(machines);
        return guard;
    }

    private static Task<CardLease> EngineAsync(GraphicsCardGuard guard, Uri engine) => guard.ForEngineAsync(engine, CancellationToken.None);

    private static Task<CardLease> OllamaAsync(GraphicsCardGuard guard) => guard.ForOllamaAsync(Ollama, CancellationToken.None);

    [Fact]
    public void A_process_joins_its_own_hold_and_the_last_part_gives_the_lock_back()
    {
        CardLockFile mine = NewLock();
        CardLockFile other = NewLock();
        CardLockHold first = mine.TryTake(alone: true)!;
        CardLockHold second = mine.TryTake(alone: true)!;
        Assert.Equal((true, false), (first.IsFirst, second.IsFirst));

        first.Dispose();
        first.Dispose();
        Assert.Null(other.TryTake(alone: true));

        second.Dispose();
        using CardLockHold? taken = other.TryTake(alone: true);
        Assert.True(taken?.IsFirst);
    }

    [Fact]
    public void Two_processes_share_the_lock_only_when_both_ask_to_share_it()
    {
        CardLockFile other = NewLock();
        using (NewLock().TryTake(alone: false))
        {
            using CardLockHold? shared = other.TryTake(alone: false);
            Assert.NotNull(shared);
            Assert.Null(other.TryTake(alone: true));
            Assert.Null(NewLock().TryTake(alone: true));
        }

        using CardLockHold? alone = NewLock().TryTake(alone: true);
        Assert.NotNull(alone);
        Assert.Null(other.TryTake(alone: false));
    }

    [Fact]
    public void The_lock_of_a_process_that_crashed_is_free_and_its_file_is_used_again()
    {
        string path = _folder.Combine("card.lock");
        using (new FileStream(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.None))
        {
            Assert.Null(NewLock().TryTake(alone: true));
        }

        using (CardLockHold? taken = NewLock().TryTake(alone: true))
        {
            Assert.NotNull(taken);
        }

        Assert.Equal(0, new FileInfo(path).Length);
    }

    [Fact]
    public async Task Many_takers_at_once_leave_the_lock_free_at_the_end()
    {
        CardLockFile mine = NewLock();

        await Parallel.ForAsync(0, 2000, async (index, _) =>
        {
            using CardLockHold? hold = mine.TryTake(alone: index % 3 == 0);
            await Task.Yield();
        });

        using CardLockHold? other = NewLock().TryTake(alone: true);
        Assert.NotNull(other);
    }

    [Fact]
    public async Task A_lock_file_that_cannot_be_made_is_logged_once_and_shuts_no_engine_out()
    {
        var logger = new RecordingLogger();
        var unusable = new CardLockFile(_folder.Combine("no-such-folder", "card.lock")) { Logger = logger };
        GraphicsCardGuard guard = NewProcess(TwoEngines, unusable);

        using CardLease first = await EngineAsync(guard, Junie);
        using CardLease second = await EngineAsync(guard, Junie);

        Assert.True(first.Verdict.Clear && second.Verdict.Clear);
        Assert.Contains("cannot be used", Assert.Single(logger.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_that_may_not_be_opened_is_not_taken_for_a_lock_in_use()
    {
        // A folder in the place of the file is refused as access denied, on every system.
        var logger = new RecordingLogger();
        Directory.CreateDirectory(_folder.Combine("card.lock"));

        using CardLockHold? hold = new CardLockFile(_folder.Combine("card.lock")) { Logger = logger }.TryTake(alone: true);

        Assert.NotNull(hold);
        Assert.Single(logger.Warnings);
    }

    [Fact]
    public async Task While_one_process_loads_an_engine_the_other_waits_and_is_then_refused_with_the_reason()
    {
        GraphicsCardGuard other = NewProcess(TwoEngines);
        using CardLease held = await EngineAsync(NewProcess(TwoEngines), Junie);

        using CardLease refused = await EngineAsync(other, Strata);

        Assert.False(refused.Verdict.Clear);
        Assert.Contains("another copy of the fleet's backend", refused.Verdict.Reason, StringComparison.Ordinal);
        Assert.Equal(30, _pauses);
        Assert.Equal(1, _computer.Count("19239 /v1/unload") + _computer.Count("8080 /v1/unload"));
    }

    [Fact]
    public async Task The_other_process_goes_ahead_as_soon_as_the_lock_is_free()
    {
        CardLease held = await EngineAsync(NewProcess(TwoEngines), Junie);
        GraphicsCardGuard other = NewProcess(TwoEngines, duringPause: () =>
        {
            held.Dispose();
            return Task.CompletedTask;
        });

        using CardLease lease = await EngineAsync(other, Strata);

        Assert.True(lease.Verdict.Clear);
        Assert.Equal(1, _pauses);
    }

    [Fact]
    public async Task Requests_of_one_process_run_side_by_side_and_all_have_to_end()
    {
        GraphicsCardGuard mine = NewProcess(TwoEngines);
        CardLease first = await EngineAsync(mine, Junie);
        CardLease second = await EngineAsync(mine, Junie);
        Assert.True(first.Verdict.Clear && second.Verdict.Clear);

        first.Dispose();
        Assert.Null(NewLock().TryTake(alone: true));

        second.Dispose();
        AssertFree();
    }

    [Fact]
    public async Task A_refusal_and_a_check_that_fails_leave_the_lock_free()
    {
        _computer.JunieBusyUnloads = int.MaxValue;
        using (CardLease refused = await EngineAsync(NewProcess(TwoEngines), Strata))
        {
            Assert.False(refused.Verdict.Clear);
            AssertFree();
        }

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NewProcess(TwoEngines).ForEngineAsync(Strata, cancelled.Token));
        AssertFree();
    }

    [Fact]
    public async Task Two_processes_that_only_use_ollama_do_not_wait_for_each_other_but_an_engine_waits_for_them()
    {
        using CardLease first = await OllamaAsync(NewProcess([]));
        using CardLease second = await OllamaAsync(NewProcess([]));
        Assert.True(first.Verdict.Clear && second.Verdict.Clear);
        Assert.Equal(0, _pauses);

        using CardLease engine = await EngineAsync(NewProcess(TwoEngines), Junie);
        Assert.False(engine.Verdict.Clear);
    }

    [Fact]
    public async Task An_ollama_request_waits_for_an_engine_that_only_the_other_process_knows()
    {
        using CardLease engine = await EngineAsync(NewProcess(TwoEngines), Junie);

        using CardLease ollama = await OllamaAsync(NewProcess([]));

        Assert.False(ollama.Verdict.Clear);
        Assert.Equal(30, _pauses);
    }

    [Fact]
    public async Task A_lab_job_has_the_lock_until_it_ends_and_its_own_ollama_requests_still_pass()
    {
        GraphicsCardGuard mine = NewProcess(TwoEngines);
        CardLease job = await mine.ForLabJobAsync(Ollama, Holder, CancellationToken.None, asksOllama: true);
        using (job.OwnRequests())
        {
            using CardLease own = await OllamaAsync(mine);
            Assert.True(own.Verdict.Clear);
        }

        using (CardLease refused = await OllamaAsync(NewProcess([])))
        {
            Assert.False(refused.Verdict.Clear);
        }

        job.Dispose();
        AssertFree();
    }

    [Fact]
    public async Task A_lab_job_that_may_still_run_from_before_a_restart_has_the_lock_too()
    {
        CardLease blocked = NewProcess([]).BlockForLabJob(Ollama, Holder);
        using (CardLease refused = await EngineAsync(NewProcess(TwoEngines), Junie))
        {
            Assert.False(refused.Verdict.Clear);
        }

        blocked.Dispose();
        AssertFree();
    }

    [Fact]
    public async Task A_lab_job_waits_for_the_other_process_and_is_refused_without_keeping_anything()
    {
        GraphicsCardGuard mine = NewProcess(TwoEngines);
        using (await EngineAsync(NewProcess(TwoEngines), Junie))
        {
            using CardLease refused = await mine.ForLabJobAsync(Ollama, Holder, CancellationToken.None);
            Assert.False(refused.Verdict.Clear);
        }

        Assert.Null(mine.LabJobOn(Ollama));
        AssertFree();
    }

    [Fact]
    public async Task An_earlier_clear_answer_is_not_trusted_once_another_process_may_have_loaded_a_model()
    {
        FleetNodeDefinition[] junieOnly = [FakeCardComputer.Junie(Junie.OriginalString)];
        GraphicsCardGuard mine = NewProcess(junieOnly);
        using (await EngineAsync(mine, Junie))
        {
        }

        // The other process has the Ollama load a model within the seconds for which the answer above is kept.
        using (await OllamaAsync(NewProcess([])))
        {
            _computer.OllamaLoaded = true;
        }

        using CardLease lease = await EngineAsync(mine, Junie);

        Assert.Equal([FakeCardComputer.OllamaModel], lease.Verdict.Unloaded);
        Assert.False(_computer.OllamaLoaded);
    }

    [Fact]
    public async Task Magnitude_keeps_the_lock_until_its_answer_has_ended()
    {
        bool answering = true;
        var waiting = new TaskCompletionSource();
        GraphicsCardGuard mine = NewProcess([FakeCardComputer.Magnitude(Magnitude.OriginalString)], duringPause: () => waiting.Task,
            isServing: _ => Volatile.Read(ref answering));
        (await EngineAsync(mine, Magnitude)).Dispose();
        Assert.Null(NewLock().TryTake(alone: true));

        Volatile.Write(ref answering, false);
        waiting.SetResult();

        for (int attempt = 0; attempt < 500 && !IsFree(); attempt++)
        {
            await Task.Delay(10);
        }

        AssertFree();
    }

    [Fact]
    public async Task An_engine_on_another_computer_does_not_take_the_lock()
    {
        GraphicsCardGuard mine = NewProcess([FakeCardComputer.Junie(), FakeCardComputer.Strata()]);

        using CardLease lease = await EngineAsync(mine, new Uri(FakeCardComputer.StrataAddress));

        Assert.True(lease.Verdict.Clear);
        AssertFree();
    }

    private bool IsFree()
    {
        using CardLockHold? hold = NewLock().TryTake(alone: true);
        return hold is not null;
    }

    private void AssertFree() => Assert.True(IsFree());
}
