using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;

namespace AgentFleet;

/// <summary>What the graphics-card guard found beside a one-model engine.</summary>
/// <param name="Clear">True when no Ollama model holds graphics memory, so the engine may load its own model.</param>
/// <param name="Unloaded">The Ollama models the guard unloaded to make it so (empty when there was nothing to do).</param>
/// <param name="Reason">When the card is not clear: why, in words for the owner. No address is in it.</param>
internal sealed record CardVerdict(bool Clear, IReadOnlyList<string> Unloaded, string? Reason)
{
    /// <summary>The verdict when nothing holds the card.</summary>
    public static CardVerdict Free { get; } = new(true, [], null);
}

/// <summary>
/// The answer of the graphics-card guard, held while the request it allowed is on its way: until it is disposed, a request to the other
/// server on that computer is not let through. A refusal holds nothing.
/// </summary>
/// <param name="verdict">Whether the request may go.</param>
/// <param name="end">Runs once when the request has been answered.</param>
internal sealed class CardLease(CardVerdict verdict, Action? end = null) : IDisposable
{
    private Action? _end = end;

    /// <summary>Whether the request may go, and what was unloaded for it.</summary>
    public CardVerdict Verdict { get; } = verdict;

    /// <inheritdoc/>
    public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
}

/// <summary>
/// Keeps an Ollama model and a one-model engine (Junie Local, Magnitude, Strata) from holding the same graphics card at the same time.
/// Neither server sees the memory the other takes after it has sized itself, so one making room for the other cannot be relied on;
/// two models too big for the card together can slow it to a crawl or freeze and restart the computer. Before the engine is asked to
/// load its model, the guard reads what the Ollama beside it holds (api/ps), unloads every model that has graphics memory (keep_alive 0,
/// the same call the engine turn-off makes) and reads again. If something still holds the card after the wait, the answer is no, with
/// the reason, and the engine is not asked. A model that runs on the processor alone holds no graphics memory and is left alone, and
/// an Ollama that is not running has nothing to clear. A clear answer is kept for a few seconds so a run of calls stays cheap.
/// Beside a Strata server it also works the other way round (<see cref="ForOllamaAsync"/>): before the fleet has an Ollama on that computer
/// load a model, Strata is asked to unload its own, and the request is refused when it cannot. The guard knows such a server only from the
/// machines it was given (<see cref="UseMachines"/>); without any it never contacts one.
/// </summary>
internal sealed class GraphicsCardGuard
{
    /// <summary>How long a clear answer is trusted before the Ollama beside the engine is read again.</summary>
    internal static readonly TimeSpan VerdictLifetime = TimeSpan.FromSeconds(3);

    // One read or unload call may take this long; a model that has to finish an answer first is waited for in the polls below.
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PollEvery = TimeSpan.FromMilliseconds(500);
    private const int PollsToWait = 30;

    // Strata ends its engine process before it answers an unload, which takes longer than a read.
    private static readonly TimeSpan StrataTimeout = TimeSpan.FromSeconds(30);

    // One client for the whole backend, as the machine connector's handlers are meant to be used: no redirect is followed.
    private static readonly HttpClient SharedClient = new(MachineConnector.Shared.CreateHandler(allowAutoRedirect: false))
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly Func<HttpClient> _client;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan, CancellationToken, Task> _pause;
    private readonly ConcurrentDictionary<string, RootState> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ComputerState> _computers = new(StringComparer.OrdinalIgnoreCase);

    // Every Strata server a machine has pointed at. One that no machine uses any more stays until it has said it holds nothing.
    private readonly ConcurrentDictionary<Uri, bool> _strataRoots = new();
    private volatile IReadOnlyList<FleetNodeDefinition> _machines = [];

    /// <summary>The guard the backend uses: real HTTP, the system clock and real waits.</summary>
    public static GraphicsCardGuard Shared { get; } = new(() => SharedClient);

    /// <summary>Creates a guard. A test passes its own client and a pause that does not wait.</summary>
    /// <param name="client">Makes the client the Ollama is asked through.</param>
    /// <param name="time">The clock a clear answer is kept on. Not set: the system clock.</param>
    /// <param name="pause">Waits between two reads while a model unloads. Not set: a real wait.</param>
    public GraphicsCardGuard(Func<HttpClient> client, TimeProvider? time = null, Func<TimeSpan, CancellationToken, Task>? pause = null)
    {
        _client = client;
        _time = time ?? TimeProvider.System;
        _pause = pause ?? ((delay, cancellationToken) => Task.Delay(delay, cancellationToken));
    }

    /// <summary>The root address of the Ollama beside an engine at this address (the same computer, Ollama's own port).</summary>
    /// <param name="engineAddress">An address of the engine, such as its chat endpoint.</param>
    public static Uri OllamaRootBeside(Uri engineAddress) => OllamaAddress.RootOf(NodeApi.OllamaBeside(engineAddress));

    /// <summary>
    /// Tells the guard which machines the fleet uses now. Called at startup and after every save. A Strata server that a save took out of
    /// use may still hold the card, so it is remembered until it has given it back.
    /// </summary>
    /// <param name="machines">The machines of the configuration.</param>
    public void UseMachines(IReadOnlyList<FleetNodeDefinition> machines)
    {
        _machines = machines;
        foreach (FleetNodeDefinition machine in machines.Where(machine => machine.IsStrata))
        {
            _strataRoots.TryAdd(OllamaAddress.RootOf(machine.OpenAiEndpoint), true);
        }
    }

    /// <summary>True when a Strata server the fleet uses, or used, is on the same computer as this address.</summary>
    /// <param name="address">An address of another server, such as an Ollama.</param>
    public bool HasEngineBeside(Uri address) => StrataBeside(address).Count > 0;

    /// <summary>
    /// Clears the card for a request to a one-model engine: no Ollama on its computer may hold graphics memory, neither the one on
    /// Ollama's own port nor any other that a machine uses. Dispose the lease when the answer has started.
    /// </summary>
    /// <param name="engineAddress">An address of the engine, such as its chat endpoint.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public Task<CardLease> ForEngineAsync(Uri engineAddress, CancellationToken cancellationToken)
    {
        ComputerState computer = StateOf(engineAddress);
        return LeaseAsync(computer, computer.Engine, computer.Ollama, "the fleet is waiting for an answer from Ollama on the same computer",
            () => ClearOllamasAsync(engineAddress, computer, cancellationToken), cancellationToken);
    }

    /// <summary>
    /// Clears the card for a request that makes an Ollama load a model: every Strata server on its computer is asked to unload, and is waited
    /// for a short while when it is busy. Anything but a clear yes from it is a refusal. Dispose the lease when the answer has started.
    /// </summary>
    /// <param name="ollamaAddress">An address of the Ollama.</param>
    /// <param name="cancellationToken">Cancels the check.</param>
    public Task<CardLease> ForOllamaAsync(Uri ollamaAddress, CancellationToken cancellationToken)
    {
        IReadOnlyList<Uri> engines = StrataBeside(ollamaAddress);
        if (engines.Count == 0)
        {
            return Task.FromResult(new CardLease(CardVerdict.Free));
        }

        ComputerState computer = StateOf(ollamaAddress);
        return LeaseAsync(computer, computer.Ollama, computer.Engine, "the fleet is waiting for an answer from Strata on the same computer",
            () => UnloadStrataAsync(engines, cancellationToken), cancellationToken);
    }

    // Takes the card for one side: not while a request of the other side is on its way, and only when the check says it is clear. What is
    // only busy is asked again for as long as a model may take to unload.
    private async Task<CardLease> LeaseAsync(ComputerState computer, OpenRequests own, OpenRequests other, string otherInUse,
        Func<Task<(CardVerdict Verdict, bool Busy)>> check, CancellationToken cancellationToken)
    {
        for (int poll = 0; ; poll++)
        {
            CardVerdict verdict;
            bool busy;
            await computer.Gate.WaitAsync(cancellationToken);
            try
            {
                (verdict, busy) = other.Any
                    ? (new CardVerdict(false, [], $"The graphics card is in use: {otherInUse}. Try again when it has finished."), true)
                    : await check();
                if (verdict.Clear)
                {
                    own.Begin();
                    return new CardLease(verdict, own.End);
                }
            }
            finally
            {
                computer.Gate.Release();
            }

            if (!busy || poll >= PollsToWait)
            {
                return new CardLease(verdict);
            }

            await _pause(PollEvery, cancellationToken);
        }
    }

    private async Task<(CardVerdict Verdict, bool Busy)> ClearOllamasAsync(Uri engineAddress, ComputerState computer, CancellationToken cancellationToken)
    {
        string name = ComputerOf(engineAddress);
        HashSet<Uri> used = [.. _machines.Where(machine => machine.IsOllama && ComputerOf(machine.OllamaRoot) == name).Select(machine => machine.OllamaRoot)];
        var unloaded = new List<string>();
        foreach (Uri root in used.Append(OllamaRootBeside(engineAddress)).DistinctBy(root => root.Port))
        {
            // Once the fleet has sent that Ollama a request of its own, a clear answer from before it proves nothing.
            CardVerdict verdict = await EnsureClearAsync(root, cancellationToken, trustRecent: !computer.Ollama.Ever, inUse: used.Contains(root));
            unloaded.AddRange(verdict.Unloaded);
            if (!verdict.Clear)
            {
                return (verdict with { Unloaded = unloaded }, false);
            }
        }

        return (new CardVerdict(true, unloaded, null), false);
    }

    private async Task<(CardVerdict Verdict, bool Busy)> UnloadStrataAsync(IReadOnlyList<Uri> engines, CancellationToken cancellationToken)
    {
        var unloaded = new List<string>();
        foreach (Uri root in engines)
        {
            StrataUnload answer = await StrataControl.UnloadAsync(_client(), root, StrataTimeout, cancellationToken);
            if (!answer.CardIsFree)
            {
                return (new CardVerdict(false, unloaded, StrataHoldsCard(answer)), answer.Outcome == StrataUnloadOutcome.Busy);
            }

            if (answer.Outcome == StrataUnloadOutcome.Unloaded)
            {
                unloaded.Add(NodeApi.LabelOf(NodeApi.Strata));
            }

            if (!_machines.Any(machine => machine.IsStrata && OllamaAddress.RootOf(machine.OpenAiEndpoint) == root))
            {
                _strataRoots.TryRemove(root, out _);
            }
        }

        return (new CardVerdict(true, unloaded, null), false);
    }

    private static string StrataHoldsCard(StrataUnload answer)
    {
        string why = answer.Outcome switch
        {
            StrataUnloadOutcome.Busy => "it is answering a request",
            StrataUnloadOutcome.RefusedKey => $"it refused the key (HTTP {answer.Status}). {NodeApi.KeyAdvice(NodeApi.Strata).TrimEnd('.')}",
            StrataUnloadOutcome.NoAnswer => "it did not answer",
            StrataUnloadOutcome.Error => $"it answered with HTTP {answer.Status}",
            _ => "it did not confirm that its model is unloaded"
        };
        return $"Strata on the same computer could not be asked off the graphics card: {why}. Ollama was left alone, because two models on one " +
               "graphics card can freeze or restart the computer. Try again later, or stop Strata.";
    }

    private IReadOnlyList<Uri> StrataBeside(Uri address)
    {
        if (_strataRoots.IsEmpty)
        {
            return [];
        }

        string name = ComputerOf(address);
        return [.. _strataRoots.Keys.Where(root => ComputerOf(root) == name)];
    }

    private ComputerState StateOf(Uri address) => _computers.GetOrAdd(ComputerOf(address), _ => new ComputerState());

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
    /// <param name="inUse">True when a machine of the fleet runs on this Ollama: one on another computer that cannot be read is then a no.</param>
    public async Task<CardVerdict> EnsureClearAsync(Uri ollamaRoot, CancellationToken cancellationToken, bool trustRecent = true, bool inUse = false)
    {
        RootState entry = _entries.GetOrAdd(ollamaRoot.GetLeftPart(UriPartial.Authority), _ => new RootState());
        await entry.Gate.WaitAsync(cancellationToken);
        try
        {
            if (trustRecent && entry.ClearAt is { } clearAt && _time.GetUtcNow() - clearAt < VerdictLifetime)
            {
                return CardVerdict.Free;
            }

            CardVerdict verdict = await CheckAsync(ollamaRoot, inUse, cancellationToken);
            entry.ClearAt = verdict.Clear ? _time.GetUtcNow() : null;
            return verdict;
        }
        finally
        {
            entry.Gate.Release();
        }
    }

    private async Task<CardVerdict> CheckAsync(Uri root, bool inUse, CancellationToken cancellationToken)
    {
        CardReading read = await ReadAsync(root, cancellationToken);
        if (read.State == CardReadOutcome.Unreadable)
        {
            // Once more: a server that is busy loading may be slow to answer, and a verdict must not rest on one slow answer.
            await _pause(PollEvery, cancellationToken);
            read = await ReadAsync(root, cancellationToken);
        }

        switch (read.State)
        {
            case CardReadOutcome.NotThere:
                return CardVerdict.Free;
            case CardReadOutcome.Unreadable when !inUse && !OllamaAddress.IsThisMachine(root):
                // Another computer's Ollama may be closed to this one by a firewall that drops the call instead of refusing it: nothing
                // can be known of it from here, and an engine there must not be shut out for that.
                return CardVerdict.Free;
            case CardReadOutcome.Unreadable:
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
            if (again.State != CardReadOutcome.Unreadable)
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
            return new CardReading(CardReadOutcome.Read, [.. loaded.Where(model => model.Vram > 0)]);
        }
        catch (HttpRequestException)
        {
            return new CardReading(CardReadOutcome.NotThere, []);
        }
        catch (Exception exception) when (exception is JsonException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new CardReading(CardReadOutcome.Unreadable, []);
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

    private enum CardReadOutcome { Read, NotThere, Unreadable }

    private sealed record CardReading(CardReadOutcome State, IReadOnlyList<OllamaApi.LoadedModel> Holders);

    private sealed class ComputerState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public OpenRequests Engine { get; } = new();

        public OpenRequests Ollama { get; } = new();
    }

    // The requests of one side that were let through and have not been answered yet.
    private sealed class OpenRequests
    {
        private int _open;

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
    }
}
