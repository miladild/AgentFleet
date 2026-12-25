using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Net.NetworkInformation;
using System.Text.Json;

namespace AgentFleet;

/// <summary>What the graphics-card guard found beside a one-model engine.</summary>
/// <param name="Clear">True when no other model holds graphics memory, so the model that is asked for may be loaded.</param>
/// <param name="Unloaded">What the guard unloaded to make it so: an Ollama model by its name, an engine's as "the model of Strata" (empty when there was nothing to do).</param>
/// <param name="Reason">When the card is not clear: why, in words for the owner. No address is in it.</param>
/// <param name="HeldByLabJob">True when it is not clear because a model lab job has the card: the computer is in use, nothing failed.</param>
internal sealed record CardVerdict(bool Clear, IReadOnlyList<string> Unloaded, string? Reason, bool HeldByLabJob = false)
{
    /// <summary>The verdict when nothing holds the card.</summary>
    public static CardVerdict Free { get; } = new(true, [], null);
}

/// <summary>
/// The answer of the graphics-card guard, held while the request it allowed is on its way: until it is disposed, a request to another
/// server on that computer is not let through. A refusal holds nothing.
/// </summary>
/// <param name="verdict">Whether the request may go.</param>
/// <param name="end">Runs once when the request has been answered.</param>
/// <param name="markOwn">Marks requests as the holder's own (see <see cref="OwnRequests"/>). Not set: the lease lets no request through.</param>
internal sealed class CardLease(CardVerdict verdict, Action? end = null, Func<IDisposable>? markOwn = null) : IDisposable
{
    private Action? _end = end;

    /// <summary>Whether the request may go, and what was unloaded for it.</summary>
    public CardVerdict Verdict { get; } = verdict;

    /// <summary>
    /// For a lab job that asks Ollama itself: until the result is disposed, the requests that the calling method makes, and the methods
    /// it calls, are the job's own and pass the guard. Every other request stays refused.
    /// </summary>
    public IDisposable OwnRequests() =>
        markOwn?.Invoke() ?? throw new InvalidOperationException("This lease was not taken for a job that asks Ollama.");

    /// <inheritdoc/>
    public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
}

/// <summary>
/// Keeps an Ollama model and a one-model engine (Junie Local, Magnitude, Strata), or two such engines, from holding the same graphics card
/// at the same time. Neither server sees the memory the other takes after it has sized itself, so one making room for the other cannot be relied on;
/// two models too big for the card together can slow it to a crawl or freeze and restart the computer. Before the engine is asked to
/// load its model, the guard reads what the Ollama beside it holds (api/ps), unloads every model that has graphics memory (keep_alive 0,
/// the same call the engine turn-off makes) and reads again. If something still holds the card after the wait, the answer is no, with
/// the reason, and the engine is not asked. A model that runs on the processor alone holds no graphics memory and is left alone, and
/// an Ollama that is not running has nothing to clear. A clear answer is kept for a few seconds so a run of calls stays cheap.
/// Beside a Strata server it also works the other way round (<see cref="ForOllamaAsync"/>): before the fleet has an Ollama on that computer
/// load a model, Strata is asked to unload its own, and the request is refused when it cannot. In the same way every other one-model engine
/// on the computer is asked to unload before one of them is asked to load. The guard knows the engines from the machines it was given
/// (<see cref="UseMachines"/>) and, on this computer, from what is installed (<see cref="Installed"/>); without any it never contacts one.
/// Before an engine or an Ollama on this computer loads a model the card's free memory is read too (<see cref="ReadMemory"/>).
/// A model lab job holds the whole card for as long as it runs (<see cref="ForLabJobAsync"/>). All of
/// this is known inside one process; what another fleet process on this computer does is kept apart by <see cref="CardLockFile"/>, taken before
/// the check and held as long as the lease.
/// </summary>
internal sealed partial class GraphicsCardGuard
{
    /// <summary>How long a clear answer is trusted before the Ollama beside the engine is read again.</summary>
    internal static readonly TimeSpan VerdictLifetime = TimeSpan.FromSeconds(3);

    // One read or unload call may take this long; a model that has to finish an answer first is waited for in the polls below.
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(500);
    private const int PollsToWait = 30;

    // One client for the whole backend, as the machine connector's handlers are meant to be used: no redirect is followed.
    private static readonly HttpClient SharedClient = new(MachineConnector.Shared.CreateHandler(allowAutoRedirect: false))
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly Func<HttpClient> _client;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan, CancellationToken, Task> _pause;
    private readonly Func<int, bool> _isListening;
    private readonly Func<Uri, CancellationToken, Task<bool>> _accepts;
    private readonly CardLockFile? _cardLock;
    private readonly ConcurrentDictionary<string, RootState> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ComputerState> _computers = new(StringComparer.OrdinalIgnoreCase);

    private volatile IReadOnlyList<FleetNodeDefinition> _machines = [];

    /// <summary>The guard the backend uses: real HTTP, the system clock, real waits and Magnitude's real program.</summary>
    public static GraphicsCardGuard Shared { get; } =
        new(() => SharedClient, stopMagnitude: MagnitudeControl.StopHereAsync, isServing: EngineRequests.Shared.IsServing,
            isListening: IsListeningHere,
            accepts: (root, cancellationToken) => MachineConnector.Shared.AcceptsConnectionAsync(root.IdnHost, root.Port, cancellationToken),
            cardLock: CardLockFile.Shared)
        {
            Installed = () => InstalledEngines.Listening(IsListeningHere, MagnitudeControl.FindProgram),
            ReadMemory = CardMemoryReader.ReadAsync,
            Reservations = CardReservationFile.Shared
        };

    /// <summary>Creates a guard. A test passes its own client and a pause that does not wait.</summary>
    /// <param name="client">Makes the client the servers are asked through.</param>
    /// <param name="time">The clock a clear answer is kept on. Not set: the system clock.</param>
    /// <param name="pause">Waits between two reads while a model unloads. Not set: a real wait.</param>
    /// <param name="stopMagnitude">Stops the model of the Magnitude on this computer. Not set: it cannot be asked, so it is never taken as unloaded.</param>
    /// <param name="isServing">True while the fleet has a request open to the engine at an address. Not set: never.</param>
    /// <param name="isListening">Whether a program on this computer listens on a port. Not set: taken as yes, so the server is asked.</param>
    /// <param name="accepts">Whether another computer accepts a connection at an address. Not set: taken as yes, so the server is asked.</param>
    /// <param name="cardLock">Keeps other fleet processes on this computer off its card. Not set: they are not looked at.</param>
    public GraphicsCardGuard(Func<HttpClient> client, TimeProvider? time = null, Func<TimeSpan, CancellationToken, Task>? pause = null,
        Func<CancellationToken, Task<EngineUnload>>? stopMagnitude = null, Func<Uri, bool>? isServing = null,
        Func<int, bool>? isListening = null, Func<Uri, CancellationToken, Task<bool>>? accepts = null,
        CardLockFile? cardLock = null)
    {
        _client = client;
        _time = time ?? TimeProvider.System;
        _pause = pause ?? ((delay, cancellationToken) => Task.Delay(delay, cancellationToken));
        _stopMagnitude = stopMagnitude;
        _isServing = isServing ?? (_ => false);
        _isListening = isListening ?? (_ => true);
        _accepts = accepts ?? ((_, _) => Task.FromResult(true));
        _cardLock = cardLock;
    }

    /// <summary>The root address of the Ollama beside an engine at this address (the same computer, Ollama's own port).</summary>
    /// <param name="engineAddress">An address of the engine, such as its chat endpoint.</param>
    public static Uri OllamaRootBeside(Uri engineAddress) => OllamaAddress.RootOf(NodeApi.OllamaBeside(engineAddress));

    /// <summary>
    /// Tells the guard which machines the fleet uses now. Called at startup and after every save. An engine that a save took out of
    /// use may still hold the card, so it is remembered until it has given it back.
    /// </summary>
    /// <param name="machines">The machines of the configuration.</param>
    public void UseMachines(IReadOnlyList<FleetNodeDefinition> machines)
    {
        _machines = machines;
        foreach (FleetNodeDefinition machine in machines.Where(machine => machine.HoldsOneModel))
        {
            _engines[OllamaAddress.RootOf(machine.OpenAiEndpoint)] = new KnownEngine(machine);
        }
    }

    /// <summary>
    /// True when a one-model engine is on the same computer as this address: one the fleet uses or used, one that runs here unlisted, or one
    /// that was starting here when the backend was restarted.
    /// </summary>
    /// <param name="address">An address of another server, such as an Ollama.</param>
    public bool HasEngineBeside(Uri address) => EnginesBeside(address).Count > 0 || StartingBeside(address) is not null;

    /// <summary>
    /// Clears the card for a request to a one-model engine. Every other one-model engine on its computer is asked to unload, and is waited
    /// for a short while when it is busy. No Ollama there may hold graphics memory either, neither the one on Ollama's own port nor any
    /// other that a machine uses. Requests to one engine run side by side. Dispose the lease when the answer has started.
    /// </summary>
    /// <param name="engineAddress">An address of the engine, such as its chat endpoint.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public Task<CardLease> ForEngineAsync(Uri engineAddress, CancellationToken cancellationToken)
    {
        ComputerState computer = StateOf(engineAddress);
        OpenRequests own = computer.Engine(engineAddress.Port, LabelAt(engineAddress));
        return SwitchAsync(engineAddress, computer, own, change => ClearForEngineAsync(engineAddress, computer, own, change, cancellationToken), cancellationToken,
            StopsMidAnswer(engineAddress) ? engineAddress : null);
    }

    /// <summary>
    /// Clears the card for a request that makes an Ollama load a model: every one-model engine on its computer is asked to unload, and is waited
    /// for a short while when it is busy. Anything but a clear yes from it is a refusal. Dispose the lease when the answer has started.
    /// While a model lab job has the card, only the job's own requests are let through. On this computer the card must also have room for a
    /// model that is not loaded yet.
    /// </summary>
    /// <param name="ollamaAddress">An address of the Ollama.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <param name="model">The model the request names. Not given: it is taken as one that is not loaded.</param>
    public Task<CardLease> ForOllamaAsync(Uri ollamaAddress, CancellationToken cancellationToken, string? model = null)
    {
        ComputerState computer = StateOf(ollamaAddress);
        if (!HasEngineBeside(ollamaAddress) && LeaseWithoutCheck(computer) is { } free)
        {
            return WithRoomForOllamaAsync(free, ollamaAddress, model, new CardSwitch(), cancellationToken);
        }

        return SwitchAsync(ollamaAddress, computer, computer.Ollama, _ => UnloadEnginesAsync(EnginesBeside(ollamaAddress), "Ollama", cancellationToken), cancellationToken,
            confirm: (lease, change) => WithRoomForOllamaAsync(lease, ollamaAddress, model, change, cancellationToken));
    }

    // Takes the card for one server: not while a request to another one is on its way, and only when the check says it is clear. What is
    // only busy is asked again for as long as a model may take to unload. Another fleet process is kept out from before the check until
    // the lease ends, and, when an engine is given as keepWhileAnswering, until that has answered in full.
    private async Task<CardLease> LeaseAsync(ComputerState computer, OpenRequests own,
        Func<Task<(CardVerdict Verdict, bool Busy)>> check, CancellationToken cancellationToken, Uri? keepWhileAnswering = null)
    {
        for (int poll = 0; ; poll++)
        {
            CardVerdict verdict;
            bool busy;
            CardLockHold? hold = null;
            await computer.Gate.WaitAsync(cancellationToken);
            try
            {
                // A lab job that has the card keeps it for hours, so that is no reason to wait; one that is still clearing it may give up.
                (verdict, busy) = computer.LabJob is { } job && !MayPass(job, own, computer)
                    ? (InUseByLabJob(job), !job.Requests.Any)
                    : computer.InUseBeside(own) is { } other
                        ? (WaitingFor(other), true)
                        : !computer.TryTakeCardLock(alone: own != computer.Ollama, out hold)
                            ? (InUseElsewhere(computer), true)
                            : await check();
                if (verdict.Clear)
                {
                    own.Begin();
                    CardLockHold? kept = hold;
                    hold = null;
                    return new CardLease(verdict, () =>
                    {
                        _ = GiveBackAsync(kept, keepWhileAnswering);
                        own.End();
                    });
                }
            }
            finally
            {
                hold?.Dispose();
                computer.Gate.Release();
            }

            if (!busy || poll >= PollsToWait)
            {
                return new CardLease(verdict);
            }

            await _pause(PollEvery, cancellationToken);
        }
    }

    // The job itself while it takes the card, and then the requests it makes to Ollama. It never needs another engine.
    private static bool MayPass(LabJobHold job, OpenRequests own, ComputerState computer) =>
        own == job.Requests || (own == computer.Ollama && job.IsOwnRequest);

    // Magnitude's program stops its model also in the middle of an answer, and another process cannot see that it is answering this one.
    // Every other engine refuses to unload while it answers.
    private bool StopsMidAnswer(Uri engineAddress) =>
        EngineAt(engineAddress)?.Machine.IsMagnitude == true;

    private async Task GiveBackAsync(CardLockHold? hold, Uri? keepWhileAnswering)
    {
        using (hold)
        {
            while (hold is not null && keepWhileAnswering is not null && _isServing(keepWhileAnswering))
            {
                await _pause(PollEvery, CancellationToken.None);
            }
        }
    }

    // An unchecked Ollama request of this process shares the lock, which keeps an engine of this process waiting too.
    private static CardVerdict InUseElsewhere(ComputerState computer) => computer.UncheckedOllama.Any
        ? WaitingFor(computer.UncheckedOllama)
        : new(false, [], "The graphics card is in use: another copy of the fleet's backend on the same computer is using it. " +
                         "Try again when it has finished, or stop the copy you do not need.");

    private static CardVerdict WaitingFor(OpenRequests other) =>
        new(false, [], $"The graphics card is in use: the fleet is waiting for an answer from {other.Server} on the same computer. " +
                       "Try again when it has finished.");

    private async Task<CardVerdict> ClearOllamasAsync(Uri engineAddress, ComputerState computer, CancellationToken cancellationToken, bool trustRecent = true, Uri? also = null)
    {
        string name = ComputerOf(engineAddress);
        HashSet<Uri> used = [.. _machines.Where(machine => machine.IsOllama && ComputerOf(machine.OllamaRoot) == name).Select(machine => machine.OllamaRoot)];
        var unloaded = new List<string>();
        foreach (Uri root in used.Append(OllamaRootBeside(engineAddress)).Append(also ?? OllamaRootBeside(engineAddress)).DistinctBy(root => root.Port))
        {
            // Once the fleet has sent that Ollama a request of its own, or another fleet process may have, a clear answer from before it
            // proves nothing.
            CardVerdict verdict = await EnsureClearAsync(root, cancellationToken, trustRecent: trustRecent && !computer.Ollama.Ever && !computer.OthersHadCard, inUse: used.Contains(root));
            unloaded.AddRange(verdict.Unloaded);
            if (!verdict.Clear)
            {
                return verdict with { Unloaded = unloaded };
            }
        }

        return new CardVerdict(true, unloaded, null);
    }

    private ComputerState StateOf(Uri address) =>
        _computers.GetOrAdd(ComputerOf(address), _ => new ComputerState(OllamaAddress.IsThisMachine(address) ? _cardLock : null));

    // Every address of this computer is one computer; another computer is known by the host its address names.
    private static string ComputerOf(Uri address) =>
        OllamaAddress.IsThisMachine(address) ? "this computer" : address.IdnHost.ToLowerInvariant();

    /// <summary>
    /// Makes sure no model of the Ollama at this root holds graphics memory, unloading the ones that do. Never throws for an Ollama
    /// that fails; only cancellation ends it early. Calls for one Ollama run one at a time, so a burst makes one check.
    /// </summary>
    /// <param name="ollamaRoot">The Ollama's root address.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    /// <param name="trustRecent">True (the usual) to accept a clear answer from the last few seconds; false to read the Ollama again,
    /// as a check made after a model was asked a question must (that question may be what put it on the card).</param>
    /// <param name="inUse">True when a machine of the fleet runs on this Ollama: one on another computer that accepts a connection and cannot be read is then a no.</param>
    public async Task<CardVerdict> EnsureClearAsync(Uri ollamaRoot, CancellationToken cancellationToken, bool trustRecent = true, bool inUse = false)
    {
        RootState entry = _entries.GetOrAdd(ollamaRoot.GetLeftPart(UriPartial.Authority), _ => new RootState());
        if (trustRecent && !inUse && entry.Silent && !OllamaAddress.IsThisMachine(ollamaRoot))
        {
            // It would be waited for in vain before every request, only to let the request go. So it is looked at beside the request:
            // from its first answer on, it is checked before a request again.
            if (entry.Look.IsCompleted)
            {
                entry.Look = LookAgainAsync(ollamaRoot, entry);
            }

            return CardVerdict.Free;
        }

        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            if (trustRecent && entry.ClearAt is { } clearAt && _time.GetUtcNow() - clearAt < VerdictLifetime)
            {
                return CardVerdict.Free;
            }

            CardVerdict verdict = await CheckAsync(ollamaRoot, inUse, cancellationToken);
            entry.Silent = ReferenceEquals(verdict, NoAnswer);
            entry.ClearAt = verdict.Clear && !entry.Silent ? _time.GetUtcNow() : null;
            return verdict;
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    // The verdict for another computer's Ollama that does not answer and that no machine uses: nothing is known, and the request may go.
    private static readonly CardVerdict NoAnswer = new(true, [], null);

    private async Task LookAgainAsync(Uri root, RootState entry)
    {
        CardReading read = await ReadAsync(root, CancellationToken.None);
        if (read.State != CardReadOutcome.NoAnswer)
        {
            entry.Silent = false;
        }
    }

    // Reads the system's own list, because a refused connection to this computer can take two seconds to come back.
    private static bool IsListeningHere(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(listener => listener.Port == port);
        }
        catch (Exception exception) when (exception is NetworkInformationException or PlatformNotSupportedException)
        {
            return true;
        }
    }

    private async Task<CardVerdict> CheckAsync(Uri root, bool inUse, CancellationToken cancellationToken)
    {
        if (inUse && !OllamaAddress.IsThisMachine(root) && !await _accepts(root, cancellationToken))
        {
            // A machine is set up for it, but it is not running: a firewall that drops the call makes that look like an Ollama that is slow
            // to answer, and the engine beside it would be shut out for good. One that runs accepts the connection however busy it is.
            return CardVerdict.Free;
        }

        CardReading read = await ReadAsync(root, cancellationToken);
        if (read.State is CardReadOutcome.Unreadable or CardReadOutcome.NoAnswer)
        {
            // Once more: a server that is busy loading may be slow to answer, and a verdict must not rest on one slow answer.
            await _pause(PollEvery, cancellationToken);
            read = await ReadAsync(root, cancellationToken);
        }

        switch (read.State)
        {
            case CardReadOutcome.NotThere:
                return CardVerdict.Free;
            case CardReadOutcome.Unreadable or CardReadOutcome.NoAnswer when !inUse && !OllamaAddress.IsThisMachine(root):
                // Another computer's Ollama may be closed to this one by a firewall that drops the call instead of refusing it: nothing
                // can be known of it from here, and an engine there must not be shut out for that.
                return read.State == CardReadOutcome.NoAnswer ? NoAnswer : CardVerdict.Free;
            case CardReadOutcome.Unreadable or CardReadOutcome.NoAnswer:
                return new CardVerdict(false, [],
                    "Ollama is running on the same computer but did not say which models it holds, so the engine was left alone: " +
                    "an Ollama model and the engine's model on one graphics card can freeze or restart the computer. Try again, or stop Ollama.");
        }

        if (read.Holders.Count == 0)
        {
            return CardVerdict.Free;
        }

        var unloaded = new List<string>();
        foreach (OllamaApi.LoadedModel holder in read.Holders)
        {
            if (await UnloadAsync(root, holder.Name, cancellationToken))
            {
                unloaded.Add(holder.Name);
            }
        }

        IReadOnlyList<OllamaApi.LoadedModel> remaining = read.Holders;
        for (int poll = 0; poll < PollsToWait; poll++)
        {
            await _pause(PollEvery, cancellationToken);
            CardReading again = await ReadAsync(root, cancellationToken);
            if (again.State is CardReadOutcome.Read or CardReadOutcome.NotThere)
            {
                remaining = again.State == CardReadOutcome.NotThere ? [] : again.Holders;
                if (remaining.Count == 0)
                {
                    return new CardVerdict(true, unloaded, null);
                }
            }
        }

        string names = string.Join(", ", remaining.Select(holder => $"{holder.Name} ({holder.VramMiB} MiB)"));
        return new CardVerdict(false, unloaded,
            $"Ollama still holds graphics memory on the same computer: {names}. The engine was left alone, because an Ollama model and the " +
            "engine's model on one graphics card can freeze or restart the computer. Unload it (ollama stop with the model's name) or stop Ollama, then try again.");
    }

    // What the Ollama holds now. A refused connection means it is not running: nothing to clear. An answer that is late, not a success
    // or not what it should be means it runs and cannot be read.
    private async Task<CardReading> ReadAsync(Uri root, CancellationToken cancellationToken)
    {
        if (OllamaAddress.IsThisMachine(root) && !_isListening(root.Port))
        {
            return new CardReading(CardReadOutcome.NotThere, []);
        }

        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(CallTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, OllamaAddress.Endpoint(root, OllamaAddress.LoadedPath));
            using HttpResponseMessage response = await _client().SendAsync(request, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                return new CardReading(CardReadOutcome.Unreadable, []);
            }

            IReadOnlyList<OllamaApi.LoadedModel> loaded = OllamaApi.ParseLoaded(await response.Content.ReadAsStringAsync(limit.Token));
            return new CardReading(CardReadOutcome.Read, loaded);
        }
        catch (HttpRequestException)
        {
            return new CardReading(CardReadOutcome.NotThere, []);
        }
        catch (JsonException)
        {
            return new CardReading(CardReadOutcome.Unreadable, []);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CardReading(CardReadOutcome.NoAnswer, []);
        }
    }

    // Asks the Ollama to drop a model at once. True when it accepted the request; the memory is given back when the model's last
    // answer has finished, which the polls wait for.
    private async Task<bool> UnloadAsync(Uri root, string model, CancellationToken cancellationToken)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(CallTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Post, OllamaAddress.Endpoint(root, OllamaAddress.GeneratePath))
            {
                Content = JsonContent.Create(new Dictionary<string, object> { ["model"] = model, ["keep_alive"] = 0 })
            };
            using HttpResponseMessage response = await _client().SendAsync(request, limit.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    private enum CardReadOutcome { Read, NotThere, Unreadable, NoAnswer }

    private sealed record CardReading(CardReadOutcome State, IReadOnlyList<OllamaApi.LoadedModel> Loaded)
    {
        // The loaded models that hold graphics memory.
        public IReadOnlyList<OllamaApi.LoadedModel> Holders { get; } = [.. Loaded.Where(model => model.Vram > 0)];
    }

    private sealed class ComputerState(CardLockFile? cardLock)
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        // The lock that other fleet processes on this computer use too; null when nothing is known of other processes.
        public CardLockFile? CardLock => cardLock;

        // True when another fleet process may have used the card between this process's last hold of the lock and the one it has now.
        // Only used inside the gate.
        public bool OthersHadCard { get; private set; }

        // False when another fleet process has the card. True without a hold when there is no lock for this computer.
        public bool TryTakeCardLock(bool alone, out CardLockHold? hold)
        {
            hold = cardLock?.TryTake(alone);
            OthersHadCard = hold is { IsFirst: true };
            return cardLock is null || hold is not null;
        }

        public OpenRequests Ollama { get; } = new("Ollama");

        // The Ollama requests that were let through without a check, because no engine there shares the card with it. A lab job waits for them.
        public OpenRequests UncheckedOllama { get; } = new("Ollama");

        private LabJobHold? _labJob;

        // The model lab job that has this computer's card, or is clearing it; null when there is none.
        public LabJobHold? LabJob => Volatile.Read(ref _labJob);

        // Null when the job now holds the computer; otherwise the job that already does.
        public LabJobHold? TryHold(LabJobHold job) => Interlocked.CompareExchange(ref _labJob, job, null);

        public void Release(LabJobHold job) => Interlocked.CompareExchange(ref _labJob, null, job);

        // A port serves one engine at a time, but a save can put another one there while requests to the first are still open.
        private readonly ConcurrentDictionary<(int Port, string Server), OpenRequests> _engines = new();

        public OpenRequests Engine(int port, string server) => _engines.GetOrAdd((port, server), _ => new OpenRequests(server));

        // Another server on this computer that has not answered the fleet yet, or null.
        public OpenRequests? InUseBeside(OpenRequests own) =>
            _engines.Values.Append(Ollama).FirstOrDefault(requests => requests != own && requests.Any);
    }

    // The requests to one server that were let through and have not been answered yet.
    private sealed class OpenRequests(string server)
    {
        private int _open;

        public string Server => server;

        public bool Any => Volatile.Read(ref _open) > 0;

        public bool Ever { get; private set; }

        public void Begin()
        {
            Ever = true;
            Interlocked.Increment(ref _open);
        }

        public void End() => Interlocked.Decrement(ref _open);
    }

    private sealed class RootState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public DateTimeOffset? ClearAt { get; set; }

        // True while this Ollama did not answer when it was last asked, and nothing was waiting for it to.
        public volatile bool Silent;

        // The latest look at a silent Ollama that ran beside the requests.
        public Task Look { get; set; } = Task.CompletedTask;
    }
}
