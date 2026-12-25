using System.Collections.Concurrent;

namespace AgentFleet;

/// <summary>
/// The real memory of the graphics card. An engine that says it unloaded is taken at its word by the checks before this one, and a program
/// the fleet does not know is not asked at all; so before an engine on this computer loads its model, the card itself is read. An engine
/// whose own model is on the card already has nothing to load, and the card is then full for a good reason.
/// </summary>
internal sealed partial class GraphicsCardGuard
{
    // The general rule for a machine that does not say how much it needs. A desktop with its programs holds one to two GiB, also on a big
    // card, while a model worth a machine of its own holds more than a quarter of the card. So whatever is above this share is taken for
    // another model or a heavy program. The floor keeps a small card, on which the desktop alone is over a quarter, usable.
    private const int OthersMayHoldOneIn = 4;
    private const int OthersMayAlwaysHoldMiB = 2048;

    // How long an engine surely keeps its model after a request began: Magnitude an hour, the others ten minutes, by their own defaults.
    private static readonly TimeSpan MagnitudeKeepsModel = TimeSpan.FromHours(1);
    private static readonly TimeSpan OthersKeepModel = TimeSpan.FromMinutes(10);

    // When the latest request that loads its model was let through to an engine; removed when the guard finds that it holds nothing.
    private readonly ConcurrentDictionary<(string Computer, int Port, string Kind), DateTimeOffset> _loadedAt = new();

    // How long after a refusal the next request is not made to wait for memory again: it only reads the card, so that requests do not queue up.
    private static readonly TimeSpan NoWaitAfterRefusal = TimeSpan.FromSeconds(10);

    // When a load was last refused for want of memory. It is only used inside this computer's gate.
    private DateTimeOffset? _refusedForMemoryAt;

    /// <summary>Reads the graphics memory of this computer. Not set: it is never read, and an engine is let through without it.</summary>
    public Func<CancellationToken, Task<CardMemoryReading>>? ReadMemory { get; init; }

    /// <summary>Tells the guard that an engine was turned off, so its next request loads its model anew and needs room on the card again.</summary>
    /// <param name="root">The engine's root address.</param>
    public void ForgetModelAt(Uri root)
    {
        if (EngineAt(root) is { } engine)
        {
            _loadedAt.TryRemove(KeyOf(engine.Machine), out _);
        }
    }

    // Makes sure the card has room for the model the engine at this address is about to load, waiting for memory that is being given back.
    private async Task<CardVerdict> EnsureMemoryAsync(Uri engineAddress, OpenRequests own, CardSwitch change, CancellationToken cancellationToken)
    {
        if (ReadMemory is not { } read || !OllamaAddress.IsThisMachine(engineAddress) || EngineAt(engineAddress)?.Machine is not { } engine)
        {
            return CardVerdict.Free;
        }

        bool? holdsItsModel = own.Any ? true : await HoldsItsModelAsync(engine, cancellationToken);
        if (holdsItsModel == true)
        {
            return CardVerdict.Free;
        }

        int pollsToWait = _refusedForMemoryAt is { } refusedAt && _time.GetUtcNow() - refusedAt < NoWaitAfterRefusal ? 0 : PollsToWait;
        bool mayBeItsOwn = holdsItsModel is null;
        bool failedBefore = false;
        for (int poll = 0; ; poll++)
        {
            CardMemoryReading reading = await read(cancellationToken);
            if (!reading.HasCard)
            {
                return CardVerdict.Free;
            }

            change.After = reading.Memory;
            if (reading.Memory is null && failedBefore)
            {
                return new CardVerdict(false, [], MemoryNotRead(engine));
            }

            failedBefore = reading.Memory is null;
            string? shortage = reading.Memory is { } memory ? ShortageFor(engine, memory) : null;
            if (reading.Memory is not null && shortage is null)
            {
                return CardVerdict.Free;
            }

            if (shortage is not null && mayBeItsOwn)
            {
                // The engine does not say whether the memory is its own model's. Once it has been asked to unload, what is left is not.
                mayBeItsOwn = false;
                EngineUnloadOutcome asked = (await UnloadOwnAsync(engine, cancellationToken)).Outcome;
                if (asked == EngineUnloadOutcome.Busy)
                {
                    return CardVerdict.Free;
                }

                if (asked == EngineUnloadOutcome.Unloaded)
                {
                    change.Unloaded.Add($"the model of {NodeApi.LabelOf(engine.Api)}");
                    pollsToWait = PollsToWait;
                }

                continue;
            }

            if (poll >= pollsToWait && shortage is not null)
            {
                // Only a wait that was made in full starts the time without one, or a run of requests would never wait again.
                _refusedForMemoryAt = pollsToWait > 0 ? _time.GetUtcNow() : _refusedForMemoryAt;
                return new CardVerdict(false, [], shortage);
            }

            await _pause(PollEvery, cancellationToken);
        }
    }

    // Whether the engine's model is on the card, or on its way there. Null when that is not known.
    private async Task<bool?> HoldsItsModelAsync(FleetNodeDefinition engine, CancellationToken cancellationToken)
    {
        if (!_isListening(engine.OpenAiEndpoint.Port))
        {
            return false;
        }

        if (engine.ReportsActivity)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(CallTimeout);
            EngineActivity? activity = null;
            try
            {
                activity = (await EngineStatus.ReadAsync(_client(), engine, _time.GetUtcNow(), limit.Token))?.Activity;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // No answer in time says nothing about the model.
            }

            if (activity is not (null or EngineActivity.Unknown))
            {
                return activity != EngineActivity.Unloaded;
            }
        }

        TimeSpan keeps = engine.IsMagnitude ? MagnitudeKeepsModel : OthersKeepModel;
        return _loadedAt.TryGetValue(KeyOf(engine), out DateTimeOffset loadedAt) && _time.GetUtcNow() - loadedAt < keeps ? true : null;
    }

    // Asks the engine that is about to be used to unload. The request this is for may be counted already as one the fleet has open to it, so
    // for Magnitude that count is not looked at: the fleet has had no request to it for longer than an answer may take.
    private async Task<EngineUnload> UnloadOwnAsync(FleetNodeDefinition engine, CancellationToken cancellationToken) =>
        engine.IsMagnitude && _stopMagnitude is { } stop ? await stop(cancellationToken) : await UnloadEngineAsync(engine, cancellationToken);

    // Why the model may not be loaded with this much memory in use, or null when there is room.
    private string? ShortageFor(FleetNodeDefinition engine, CardMemory memory)
    {
        int? needed = NeededMiB(engine);
        int othersMayHold = Math.Max(memory.TotalMiB / OthersMayHoldOneIn, OthersMayAlwaysHoldMiB);
        if (needed is { } wanted ? memory.FreeMiB >= wanted : memory.UsedMiB <= othersMayHold)
        {
            return null;
        }

        string rule = needed is { } setting
            ? $"the machine's freeGraphicsMemoryMiB asks for {setting} MiB free"
            : $"the fleet loads a model only while other programs hold {othersMayHold} MiB or less";
        return $"The graphics card has too little free memory for the model of {NodeApi.LabelOf(engine.Api)}: {memory.UsedMiB} of {memory.TotalMiB} MiB " +
               $"are in use and {memory.FreeMiB} MiB are free, but {rule}. The engine was left alone, because a full graphics card can freeze or restart " +
               "the computer. Close the program that uses the card, such as a game, an image tool or another model server, then try again.";
    }

    private static string MemoryNotRead(FleetNodeDefinition engine) =>
        $"The free memory of the graphics card could not be read (nvidia-smi gave no answer), so the model of {NodeApi.LabelOf(engine.Api)} was not loaded: " +
        "a full graphics card can freeze or restart the computer. Try again; if it stays like this, restart the computer or its graphics driver.";

    // The most that a machine on this engine asks for, or null when none says.
    private int? NeededMiB(FleetNodeDefinition engine) =>
        _machines.Where(machine => machine.HoldsOneModel && KeyOf(machine) == KeyOf(engine)).Max(machine => machine.FreeGraphicsMemoryMiB);

    private static (string Computer, int Port, string Kind) KeyOf(FleetNodeDefinition engine) =>
        (ComputerOf(engine.OpenAiEndpoint), engine.OpenAiEndpoint.Port, NodeApi.KindOf(engine.Api));
}
