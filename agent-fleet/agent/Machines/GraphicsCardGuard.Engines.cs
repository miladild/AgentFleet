using System.Collections.Concurrent;

namespace AgentFleet;

/// <summary>
/// The one-model engines on a computer, and how each is asked off the graphics card: Strata and Junie Local over HTTP, Magnitude with its
/// own program on this computer only. Two big models on one card can freeze and restart the computer, so an engine counts as off the card
/// only when it says so or when nothing listens at its address.
/// </summary>
internal sealed partial class GraphicsCardGuard
{
    // An engine ends its model's process before it answers an unload, which takes longer than a read.
    private static readonly TimeSpan UnloadTimeout = TimeSpan.FromSeconds(30);

    private readonly Func<CancellationToken, Task<EngineUnload>>? _stopMagnitude;
    private readonly Func<Uri, bool> _isServing;

    // When the Magnitude on this computer, the only one that can be stopped from here, was last stopped. It is only used inside that computer's gate.
    private StoppedAt? _magnitudeStoppedAt;

    // Every one-model engine a machine has pointed at, by its root address.
    private readonly ConcurrentDictionary<Uri, KnownEngine> _engines = new();

    private async Task<(CardVerdict Verdict, bool Busy)> ClearForEngineAsync(Uri engineAddress, ComputerState computer, OpenRequests own,
        CardSwitch change, CancellationToken cancellationToken)
    {
        (CardVerdict engines, bool busy) = await UnloadEnginesAsync(EnginesBeside(engineAddress), "The engine", cancellationToken);
        if (!engines.Clear)
        {
            return (engines, busy);
        }

        CardVerdict ollamas = await ClearOllamasAsync(engineAddress, computer, cancellationToken);
        CardVerdict verdict = ollamas.Clear ? await EnsureMemoryAsync(engineAddress, own, change, cancellationToken) : ollamas;
        if (verdict.Clear && EngineAt(engineAddress) is { } engine)
        {
            // The request that goes out now loads its model, also when a save has taken the engine out of use since.
            engine.MayHoldCard = true;
            _loadedAt[KeyOf(engine.Machine)] = _time.GetUtcNow();
        }

        return (verdict with { Unloaded = [.. engines.Unloaded, .. ollamas.Unloaded] }, false);
    }

    private async Task<(CardVerdict Verdict, bool Busy)> UnloadEnginesAsync(IEnumerable<KnownEngine> engines, string leftAlone, CancellationToken cancellationToken)
    {
        var unloaded = new List<string>();
        foreach (KnownEngine engine in engines)
        {
            EngineUnload answer = await UnloadEngineAsync(engine.Machine, cancellationToken);
            string label = NodeApi.LabelOf(engine.Machine.Api);
            if (!answer.CardIsFree)
            {
                return (new CardVerdict(false, unloaded, EngineHoldsCard(label, answer.Why, leftAlone)), answer.Outcome == EngineUnloadOutcome.Busy || answer.MayPass);
            }

            if (answer.Outcome == EngineUnloadOutcome.Unloaded)
            {
                unloaded.Add($"the model of {label}");
            }

            // One in use is asked every time; one no machine uses any more is left alone once it has said it holds nothing.
            engine.MayHoldCard = IsInUse(engine);
        }

        return (new CardVerdict(true, unloaded, null), false);
    }

    private static string EngineHoldsCard(string label, string why, string leftAlone) =>
        $"{label} on the same computer could not be asked off the graphics card: {why}. {leftAlone} was left alone, because two models on one " +
        $"graphics card can freeze or restart the computer. Try again later, or stop {label}.";

    private async Task<EngineUnload> UnloadEngineAsync(FleetNodeDefinition machine, CancellationToken cancellationToken)
    {
        EngineUnload answer = machine.IsMagnitude ? await UnloadMagnitudeAsync(machine, cancellationToken)
            : machine.IsJunie ? await UnloadJunieAsync(machine, cancellationToken)
            : await UnloadOverHttpAsync(machine, cancellationToken);
        if (answer.CardIsFree)
        {
            _loadedAt.TryRemove(KeyOf(machine), out _);
        }

        return answer;
    }

    private Task<EngineUnload> UnloadOverHttpAsync(FleetNodeDefinition machine, CancellationToken cancellationToken) =>
        EngineUnloadRequest.SendAsync(_client(), machine.Api, OllamaAddress.RootOf(machine.OpenAiEndpoint), UnloadTimeout, cancellationToken);

    // Junie Local loads its model by itself after it was started. "No model loaded" is no yes then, so its status is read as well; a
    // version that has no status is taken at its word.
    private async Task<EngineUnload> UnloadJunieAsync(FleetNodeDefinition machine, CancellationToken cancellationToken)
    {
        EngineUnload answer = await UnloadOverHttpAsync(machine, cancellationToken);
        if (answer.Outcome != EngineUnloadOutcome.NothingLoaded)
        {
            return answer;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CallTimeout);
        try
        {
            EngineState? state = await EngineStatus.ReadAsync(_client(), machine, _time.GetUtcNow(), limit.Token);
            return state is { Activity: EngineActivity.Loading or EngineActivity.Idle or EngineActivity.Busy }
                ? new EngineUnload(EngineUnloadOutcome.Busy, "it is loading its model")
                : answer;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return EngineUnload.Failed("it did not say in time whether it is loading its model");
        }
    }

    // Magnitude's program stops the model also in the middle of an answer, so the fleet's own open requests are looked at first.
    private async Task<EngineUnload> UnloadMagnitudeAsync(FleetNodeDefinition machine, CancellationToken cancellationToken)
    {
        // Stopping it starts a program, which is slow for a run of requests to the engine beside it. A request of the fleet's own to it
        // since then loaded its model again (see _loadedAt), so the answer from a moment ago does not count any more.
        if (OllamaAddress.IsThisMachine(machine.OpenAiEndpoint) && _magnitudeStoppedAt is { } stopped && _time.GetUtcNow() - stopped.At < VerdictLifetime && !_loadedAt.ContainsKey(KeyOf(machine)))
        {
            return new EngineUnload(EngineUnloadOutcome.Unloaded);
        }

        if (await MagnitudeWithoutStoppingAsync(machine, cancellationToken) is { } known)
        {
            return known;
        }

        EngineUnload answer = await _stopMagnitude!(cancellationToken);
        _magnitudeStoppedAt = answer.CardIsFree ? new StoppedAt(_time.GetUtcNow()) : null;
        return answer;
    }

    // What is known without stopping Magnitude: it does not run, it is at work, or it cannot be stopped from here. Null when it can be stopped.
    private async Task<EngineUnload?> MagnitudeWithoutStoppingAsync(FleetNodeDefinition machine, CancellationToken cancellationToken)
    {
        if (!await IsListeningAsync(machine, cancellationToken))
        {
            return new EngineUnload(EngineUnloadOutcome.NotRunning);
        }

        if (_isServing(machine.OpenAiEndpoint))
        {
            return EngineUnload.Busy;
        }

        return _stopMagnitude is not null && OllamaAddress.IsThisMachine(machine.OpenAiEndpoint)
            ? null
            : EngineUnload.Failed("the fleet can stop its model only on the computer the fleet's backend runs on");
    }

    // Reading the model list loads nothing. Only a refused connection says that nothing listens; whatever else happens, something may.
    private async Task<bool> IsListeningAsync(FleetNodeDefinition machine, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CallTimeout);
        try
        {
            using HttpRequestMessage request = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Get, machine.ModelsEndpoint), machine.Api);
            using HttpResponseMessage response = await _client().SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return true;
        }
        catch (HttpRequestException exception)
        {
            return !EngineUnloadRequest.IsRefusedConnection(exception);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return true;
        }
    }

    // The other engines on the computer of this address that may hold the card. A computer and a port are one server, whichever of the
    // computer's names the address has; when a save put another engine there, the one in use now counts, and one a machine names counts
    // before one that is only installed.
    private IReadOnlyList<KnownEngine> EnginesBeside(Uri address)
    {
        IReadOnlyList<KnownEngine> installed = InstalledOn(address);
        if (_engines.IsEmpty && installed.Count == 0)
        {
            return [];
        }

        string name = ComputerOf(address);
        return [.. _engines.Values
            .Select(engine => (Engine: engine, InUse: IsInUse(engine)))
            .Where(known => (known.InUse || known.Engine.MayHoldCard) &&
                            known.Engine.Root.Port != address.Port && ComputerOf(known.Engine.Root) == name)
            .OrderByDescending(known => known.InUse)
            .Select(known => known.Engine)
            .Concat(installed.Where(engine => engine.Root.Port != address.Port))
            .DistinctBy(engine => engine.Root.Port)];
    }

    // The engine at this address, whichever of the computer's names it has; the one a machine uses now when there were two. Null when no
    // machine has named one there.
    private KnownEngine? EngineAt(Uri address)
    {
        string name = ComputerOf(address);
        return _engines.Values.Where(engine => engine.Root.Port == address.Port && ComputerOf(engine.Root) == name).MaxBy(IsInUse);
    }

    private bool IsInUse(KnownEngine engine) =>
        _machines.Any(machine => machine.HoldsOneModel && OllamaAddress.RootOf(machine.OpenAiEndpoint) == engine.Root);

    private string LabelAt(Uri address) =>
        _engines.TryGetValue(OllamaAddress.RootOf(address), out KnownEngine? engine) ? NodeApi.LabelOf(engine.Machine.Api) : "another engine";

    private sealed record StoppedAt(DateTimeOffset At);

    // An engine, and whether it may hold the card when no machine uses it any more.
    private sealed class KnownEngine(FleetNodeDefinition machine)
    {
        private volatile bool _mayHoldCard = true;

        public FleetNodeDefinition Machine => machine;

        public Uri Root { get; } = OllamaAddress.RootOf(machine.OpenAiEndpoint);

        public bool MayHoldCard { get => _mayHoldCard; set => _mayHoldCard = value; }
    }
}
