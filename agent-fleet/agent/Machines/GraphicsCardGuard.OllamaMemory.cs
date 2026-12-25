namespace AgentFleet;

/// <summary>
/// The room on the graphics card for a model that the Ollama on this computer is about to load. Ollama shares the card out among its own
/// models, so only what other programs hold counts. A model it has loaded already needs no room, and one that a request of the fleet is
/// having it load fills the card for a good reason.
/// </summary>
internal sealed partial class GraphicsCardGuard
{
    // A computer without an NVIDIA card is not looked at again for this long, so that its Ollama costs nothing extra.
    private static readonly TimeSpan NoCardLasts = TimeSpan.FromMinutes(10);

    // One request at a time looks at the card for Ollama: those beside it then find its load on the way, or its reading.
    private readonly SemaphoreSlim _ollamaMemoryGate = new(1, 1);
    private readonly MemoryRefusal _ollamaRefusal = new();
    private RecentReading? _ollamaReading;

    // The requests to the Ollamas of this computer that were let through and have not been answered yet. It is its own lock.
    private readonly List<OllamaRequest> _ollamaRequests = [];

    // Keeps the lease of an Ollama request only when the card has room for its model. It waits with the lease in hand, so that no engine
    // takes the card meanwhile while other Ollama requests go on.
    private async Task<CardLease> WithRoomForOllamaAsync(CardLease lease, Uri ollamaAddress, string? model, CardSwitch change, CancellationToken cancellationToken)
    {
        if (!lease.Verdict.Clear || ReadMemory is not { } read || !OllamaAddress.IsThisMachine(ollamaAddress) || HasNoCard())
        {
            return lease;
        }

        var request = new OllamaRequest(OllamaAddress.RootOf(ollamaAddress), model);
        CardVerdict verdict;
        try
        {
            verdict = await EnsureMemoryForOllamaAsync(request, read, change, cancellationToken);
        }
        catch
        {
            lease.Dispose();
            throw;
        }

        if (!verdict.Clear)
        {
            lease.Dispose();
            return new CardLease(verdict with { Unloaded = lease.Verdict.Unloaded });
        }

        return new CardLease(lease.Verdict, () =>
        {
            lock (_ollamaRequests)
            {
                _ollamaRequests.Remove(request);
            }

            lease.Dispose();
        });
    }

    // A request that is let through is noted before the next one is looked at.
    private async Task<CardVerdict> EnsureMemoryForOllamaAsync(OllamaRequest request, Func<CancellationToken, Task<CardMemoryReading>> read,
        CardSwitch change, CancellationToken cancellationToken)
    {
        if (IsLoaded(request, await ReadAsync(request.Root, cancellationToken)))
        {
            Note(request);
            return CardVerdict.Free;
        }

        await _ollamaMemoryGate.WaitAsync(cancellationToken);
        try
        {
            CardReading ollama = await ReadAsync(request.Root, cancellationToken);
            CardVerdict verdict = NeedsNoRoom(request, ollama)
                ? CardVerdict.Free
                : await WaitForRoomAsync(NodeApi.LabelOf(NodeApi.Ollama), ReadOrReuseAsync, ShortageAsync, _ollamaRefusal, change, cancellationToken);
            if (verdict.Clear)
            {
                Note(request);
            }

            return verdict;
        }
        finally
        {
            _ollamaMemoryGate.Release();
        }

        // Requests that waited for the one before them are answered from its last reading instead of each starting nvidia-smi.
        async Task<CardMemoryReading> ReadOrReuseAsync(bool again, CancellationToken token)
        {
            if (again || _ollamaReading is not { } recent || _time.GetUtcNow() - recent.At >= PollEvery)
            {
                CardMemoryReading reading = await read(token);
                _ollamaReading = recent = new RecentReading(reading, _time.GetUtcNow());
            }

            return recent.Reading;
        }

        // Ollama is asked again with every reading: another program may have had it load or drop a model meanwhile.
        async Task<string?> ShortageAsync(CardMemory memory)
        {
            CardReading ollama = await ReadAsync(request.Root, cancellationToken);
            if (NeedsNoRoom(request, ollama))
            {
                return null;
            }

            int own = (int)Math.Min(ollama.Holders.Sum(holder => holder.VramMiB), memory.UsedMiB);
            return ShortageFor(NodeApi.LabelOf(NodeApi.Ollama), NeededMiB(request), memory with { UsedMiB = memory.UsedMiB - own },
                own > 0 ? $", not counting the {own} MiB of Ollama's own models" : string.Empty);
        }
    }

    private bool HasNoCard() => _ollamaReading is { Reading.HasCard: false } last && _time.GetUtcNow() - last.At < NoCardLasts;

    private static bool IsLoaded(OllamaRequest request, CardReading ollama) =>
        ollama.State == CardReadOutcome.NotThere || ollama.Loaded.Any(loaded => EngineSwitch.SameModel(loaded.Name, request.Model));

    // Also true while a request that was let through is having the same Ollama load a model that is not on its list yet: the memory in use
    // cannot be told from that model's then, and Ollama fits the next one in beside it.
    private bool NeedsNoRoom(OllamaRequest request, CardReading ollama)
    {
        if (IsLoaded(request, ollama))
        {
            return true;
        }

        lock (_ollamaRequests)
        {
            return _ollamaRequests.Any(open => open.Root.Port == request.Root.Port &&
                                               !ollama.Holders.Any(holder => EngineSwitch.SameModel(holder.Name, open.Model)));
        }
    }

    private void Note(OllamaRequest request)
    {
        lock (_ollamaRequests)
        {
            _ollamaRequests.Add(request);
        }
    }

    // The most that a machine with this model on this Ollama asks for, or null when none says.
    private int? NeededMiB(OllamaRequest request) =>
        _machines.Where(machine => machine.IsOllama && OllamaAddress.IsThisMachine(machine.OllamaRoot) && machine.OllamaRoot.Port == request.Root.Port &&
                                   EngineSwitch.SameModel(machine.Model, request.Model))
            .Max(machine => machine.FreeGraphicsMemoryMiB);

    // A class, not a record: two requests for one model are two requests.
    private sealed class OllamaRequest(Uri root, string? model)
    {
        public Uri Root => root;

        public string? Model => model;
    }

    private sealed record RecentReading(CardMemoryReading Reading, DateTimeOffset At);
}
