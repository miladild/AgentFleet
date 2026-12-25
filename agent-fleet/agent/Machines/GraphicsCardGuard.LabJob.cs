namespace AgentFleet;

/// <summary>What stands between a model lab job and the graphics card, found out without unloading anything.</summary>
/// <param name="Clear">True when nothing known stands in the way.</param>
/// <param name="Loaded">The one-model engines that hold their model now and would be asked to unload it.</param>
/// <param name="Reason">When it is not clear: why, in words for the owner. No address is in it.</param>
internal sealed record CardOutlook(bool Clear, IReadOnlyList<string> Loaded, string? Reason);

/// <summary>
/// The model lab's hold on a graphics card. A training job needs the whole card for hours: every one-model engine on the computer gives
/// its model back first, and until the job ends every request that would load a model there is refused at once. The job starts no engine
/// and no Ollama; both load their model again on the first request after it.
/// </summary>
internal sealed partial class GraphicsCardGuard
{
    // The lab job that the requests of the current flow of calls belong to (see CardLease.OwnRequests).
    private static readonly AsyncLocal<LabJobHold?> OwnJob = new();

    /// <summary>
    /// Takes the graphics card of a computer for a model lab job, for as long as the lease is held. Every one-model engine there is asked
    /// to unload, whichever engine it is, and is waited for a short while when it is busy; then no Ollama there may hold graphics memory.
    /// On this computer the card is read after that: what other programs still hold may be no more than a desktop needs.
    /// When the card does not come free, the lease carries the reason and holds nothing.
    /// </summary>
    /// <param name="ollamaAddress">The address of the Ollama on the job's computer. It names the computer; the Ollama need not run.</param>
    /// <param name="holder">What the job is doing, in words that can follow a colon, without the last full stop.</param>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <param name="asksOllama">True for a job that has Ollama load models itself: its requests pass inside <see cref="CardLease.OwnRequests"/>.</param>
    public async Task<CardLease> ForLabJobAsync(Uri ollamaAddress, string holder, CancellationToken cancellationToken, bool asksOllama = false)
    {
        ComputerState computer = StateOf(ollamaAddress);
        var job = new LabJobHold(holder, asksOllama);
        if (computer.TryHold(job) is { } other)
        {
            return new CardLease(InUseByLabJob(other));
        }

        bool taken = false;
        try
        {
            CardLease lease = await SwitchAsync(ollamaAddress, computer, job.Requests, change => ClearForLabJobAsync(ollamaAddress, computer, change, cancellationToken), cancellationToken);
            taken = lease.Verdict.Clear;
            return taken ? new CardLease(lease.Verdict, () => EndLabJob(computer, job, lease), asksOllama ? job.MarkOwn : null) : lease;
        }
        finally
        {
            if (!taken)
            {
                computer.Release(job);
            }
        }
    }

    /// <summary>
    /// Refuses every request that would load a model on a computer, without clearing anything: for the time in which a job of an earlier
    /// run of the backend may still be using the card. Other fleet processes are kept out as well, unless one is using the card just then.
    /// </summary>
    /// <param name="address">An address on the computer.</param>
    /// <param name="holder">What is going on, in words that can follow a colon, without the last full stop.</param>
    public CardLease BlockForLabJob(Uri address, string holder)
    {
        ComputerState computer = StateOf(address);
        var job = new LabJobHold(holder, asksOllama: false);
        job.Requests.Begin();
        if (computer.TryHold(job) is { } other)
        {
            return new CardLease(InUseByLabJob(other));
        }

        CardLockHold? hold = computer.CardLock?.TryTake(alone: true);
        return new CardLease(CardVerdict.Free, () => EndLabJob(computer, job, hold));
    }

    // The card is free for other processes first: a request of this one that comes in between waits for the job, not for them.
    private static void EndLabJob(ComputerState computer, LabJobHold job, IDisposable? hold)
    {
        hold?.Dispose();
        computer.Release(job);
    }

    /// <summary>What the model lab job that has this computer's graphics card is doing; null when there is none.</summary>
    /// <param name="address">An address on the computer.</param>
    public string? LabJobOn(Uri address) => StateOf(address).LabJob?.Requests.Server;

    /// <summary>True while a model lab job on this computer has its Ollama load models.</summary>
    /// <param name="address">An address on the computer.</param>
    public bool LabJobAsksOllama(Uri address) => StateOf(address).LabJob is { AsksOllama: true };

    /// <summary>
    /// Whether a lab job could take the graphics card now, as far as reading tells: nothing is loaded, unloaded or stopped. An engine
    /// that does not say what it is doing is not an obstacle here; the job itself asks it to unload.
    /// </summary>
    /// <param name="ollamaAddress">The address of the Ollama on the job's computer.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    public async Task<CardOutlook> LookForLabJobAsync(Uri ollamaAddress, CancellationToken cancellationToken)
    {
        ComputerState computer = StateOf(ollamaAddress);
        if (computer.LabJob is { } job)
        {
            return new CardOutlook(false, [], InUseByLabJob(job).Reason);
        }

        if (await KeptForStartAsync(ollamaAddress, cancellationToken) is { } kept)
        {
            return new CardOutlook(false, [], kept.Reason);
        }

        var loaded = new List<string>();
        foreach (KnownEngine engine in EnginesBeside(ollamaAddress))
        {
            string label = NodeApi.LabelOf(engine.Machine.Api);
            (string? obstacle, bool holdsModel) = engine.Machine.IsMagnitude
                ? await LookAtMagnitudeAsync(engine.Machine, cancellationToken)
                : await LookAtStatusAsync(engine.Machine, cancellationToken);
            if (obstacle is not null)
            {
                return new CardOutlook(false, loaded, $"{label} on the same computer needs the graphics card: {obstacle}.");
            }

            if (holdsModel)
            {
                loaded.Add(label);
            }
        }

        return new CardOutlook(true, loaded, null);
    }

    private async Task<(string? Obstacle, bool HoldsModel)> LookAtMagnitudeAsync(FleetNodeDefinition machine, CancellationToken cancellationToken)
    {
        // Magnitude does not say whether its model is loaded, only that it runs.
        EngineUnload? known = await MagnitudeWithoutStoppingAsync(machine, cancellationToken);
        return known is { CardIsFree: false } obstacle ? (obstacle.Why, false) : (null, false);
    }

    private async Task<(string? Obstacle, bool HoldsModel)> LookAtStatusAsync(FleetNodeDefinition machine, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CallTimeout);
        EngineActivity? activity;
        try
        {
            activity = (await EngineStatus.ReadAsync(_client(), machine, _time.GetUtcNow(), limit.Token))?.Activity;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            activity = null;
        }

        return activity switch
        {
            EngineActivity.Busy => (EngineUnload.Busy.Why, true),
            EngineActivity.Loading => ("it is loading its model", false),
            _ => (null, activity == EngineActivity.Idle)
        };
    }

    // Lets an Ollama request through on a computer where nothing has to be cleared for it. It is counted first and the job looked for after,
    // while a job is announced first and the requests looked for after, so one always sees the other. Null when a lab job is there, or another
    // fleet process has the card to itself: the request then has to wait its turn.
    private static CardLease? LeaseWithoutCheck(ComputerState computer)
    {
        computer.UncheckedOllama.Begin();
        CardLockHold? hold = computer.LabJob is null ? computer.CardLock?.TryTake(alone: false) : null;
        if (computer.LabJob is null && (hold is not null || computer.CardLock is null))
        {
            return new CardLease(CardVerdict.Free, End);
        }

        End();
        return null;

        void End()
        {
            hold?.Dispose();
            computer.UncheckedOllama.End();
        }
    }

    private async Task<(CardVerdict Verdict, bool Busy)> ClearForLabJobAsync(Uri ollamaAddress, ComputerState computer, CardSwitch change, CancellationToken cancellationToken)
    {
        if (computer.UncheckedOllama.Any)
        {
            return (WaitingFor(computer.UncheckedOllama), true);
        }

        (CardVerdict engines, bool busy) = await UnloadEnginesAsync(EnginesBeside(ollamaAddress), "The model lab job", cancellationToken);
        if (!engines.Clear)
        {
            return (engines, busy);
        }

        // Requests the guard did not check may have loaded a model a moment ago, so no earlier answer of an Ollama is trusted.
        CardVerdict ollamas = await ClearOllamasAsync(ollamaAddress, computer, cancellationToken, trustRecent: false, also: OllamaAddress.RootOf(ollamaAddress));
        CardVerdict card = ollamas.Clear ? await EnsureMemoryForLabJobAsync(ollamaAddress, change, cancellationToken) : ollamas;
        return (card with { Unloaded = [.. engines.Unloaded, .. ollamas.Unloaded] }, false);
    }

    private static CardVerdict InUseByLabJob(LabJobHold job) =>
        new(false, [], $"The graphics card is in use: {job.Requests.Server}. Try again when that has finished.", HeldByLabJob: true);

    // A lab job's hold on a computer. It is announced before the card is cleared; its slot is open once the job has the card.
    private sealed class LabJobHold(string holder, bool asksOllama)
    {
        public OpenRequests Requests { get; } = new(holder);

        public bool AsksOllama => asksOllama;

        // Whether the request that is being looked at was made by this job.
        public bool IsOwnRequest => OwnJob.Value == this;

        public IDisposable MarkOwn()
        {
            LabJobHold? before = OwnJob.Value;
            OwnJob.Value = this;
            return new EndOfOwnRequests(before);
        }
    }

    private sealed class EndOfOwnRequests(LabJobHold? before) : IDisposable
    {
        public void Dispose() => OwnJob.Value = before;
    }
}
