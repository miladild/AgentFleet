namespace AgentFleet;

/// <summary>What the turn-off after one save did so far: running until every engine has answered, then done with one line each.</summary>
/// <param name="Id">Counts up with each save that started one, so a reader can tell a newer one from the one it waits for.</param>
/// <param name="State">"running" or "done".</param>
/// <param name="Items">One line per engine; empty while running.</param>
internal sealed record EngineTurnOffReport(long Id, string State, IReadOnlyList<EngineTurnOffItem> Items)
{
    /// <summary>The engines are still being turned off.</summary>
    public const string Running = "running";

    /// <summary>Every engine has answered or timed out.</summary>
    public const string Done = "done";
}

/// <summary>What the turn-off reads about the fleet, faked in tests.</summary>
/// <param name="Enabled">The engines.turnOffUnused setting, read when a save is made.</param>
/// <param name="FleetBusy">Why no engine may be turned off now (a plan or a long lab job is running), in words that can follow
/// "Did not turn off Ollama on this computer: "; null when nothing stands in the way.</param>
/// <param name="IsServing">True while the fleet has a request open to the engine at this address.</param>
/// <param name="IsThisComputer">True for an address on the computer the backend runs on.</param>
/// <param name="CardGuard">Keeps new requests to an engine back while it is turned off.</param>
internal sealed record EngineTurnOffSeams(
    Func<bool> Enabled, Func<string?> FleetBusy, Func<Uri, bool> IsServing, Func<Uri, bool> IsThisComputer, GraphicsCardGuard CardGuard);

/// <summary>
/// After a save that switched a machine to another engine or address, turns off the engines that machine no longer uses (see
/// EngineSwitch for which ones, EngineControl for how), so the engine just chosen has the machine's graphics memory to itself. It
/// runs in the background once the save has been applied: the save never waits for an engine and never fails because of one.
/// Every engine is asked at the same time, each with a short time limit. An engine is left as it is while a plan or a long lab job
/// runs, or while the fleet has a request open to it; a request that comes while it is turned off waits until that is done. Each outcome is logged and kept as the latest report for the Config panel.
/// </summary>
internal sealed class EngineTurnOff(EngineControl control, EngineTurnOffSeams seams, ILogger logger)
{
    private readonly object _gate = new();
    private long _lastId;
    private EngineTurnOffReport? _latest;

    /// <summary>The report of the latest save that turned engines off, or null when none has since the backend started.</summary>
    public EngineTurnOffReport? Latest
    {
        get
        {
            lock (_gate)
            {
                return _latest;
            }
        }
    }

    /// <summary>The background work of the latest start, for tests to wait on.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Starts turning off what a save left unused and returns the running report, or null when the setting is off, the save switched
    /// no machine, or the switch left no engine unused. Returns at once.
    /// </summary>
    /// <param name="before">The machines in use before the save.</param>
    /// <param name="after">The machines as saved.</param>
    /// <param name="triageModel">The routing model as saved, which is never unloaded.</param>
    public EngineTurnOffReport? Start(IReadOnlyList<FleetNodeDefinition> before, IReadOnlyList<FleetNodeDefinition> after, string? triageModel)
    {
        if (!seams.Enabled() || !EngineSwitch.Switched(before, after))
        {
            return null;
        }

        IReadOnlyList<EngineTarget> targets = EngineSwitch.Targets(before, after, triageModel, seams.IsThisComputer);
        if (targets.Count == 0)
        {
            return null;
        }

        EngineTurnOffReport running;
        lock (_gate)
        {
            running = new EngineTurnOffReport(++_lastId, EngineTurnOffReport.Running, []);
            _latest = running;
        }

        // Task.Run so the save's answer never waits for the first engine call, which would otherwise run on this thread.
        Task work = Task.Run(() => RunAsync(running.Id, targets));
        Work = work;
        return running;
    }

    private async Task RunAsync(long id, IReadOnlyList<EngineTarget> targets)
    {
        string? busy = Busy();
        EngineTurnOffItem[] items = await Task.WhenAll(targets.Select(target => OneAsync(target, busy)));
        foreach (EngineTurnOffItem item in items)
        {
            logger.LogInformation("After the machine switch: {Outcome}", item.Message);
        }

        lock (_gate)
        {
            // A newer save's report is never replaced by an older one that finished later.
            if (_latest is null || _latest.Id <= id)
            {
                _latest = new EngineTurnOffReport(id, EngineTurnOffReport.Done, items);
            }
        }
    }

    private async Task<EngineTurnOffItem> OneAsync(EngineTarget target, string? busy)
    {
        string engine = $"{EngineControl.LabelOf(target.Api)} {target.Where}";
        if (busy is not null)
        {
            return new(target.Api, EngineTurnOffItem.Skipped, $"Did not turn off {engine}: {busy}.");
        }

        try
        {
            EngineTurnOffItem? item = null;
            string? refusal = await seams.CardGuard.TurnOffAsync(target.Root, target.Api == NodeApi.Ollama,
                async () => item = await UnlessServingAsync(target, engine), CancellationToken.None);
            return item ?? new(target.Api, EngineTurnOffItem.Skipped, $"Did not turn off {engine}: {refusal}.");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            logger.LogWarning(exception, "Turning off {Engine} after the machine switch failed.", engine);
            return new(target.Api, EngineTurnOffItem.Failed, $"Could not turn off {engine}: something went wrong; the backend's log has the details.");
        }
    }

    // The guard counts a request only until its answer starts, so an answer that is still being streamed is looked for here.
    private async Task<EngineTurnOffItem> UnlessServingAsync(EngineTarget target, string engine)
    {
        if (seams.IsServing(target.Root))
        {
            return new(target.Api, EngineTurnOffItem.Skipped, $"Did not turn off {engine}: the fleet is sending it a request right now.");
        }

        EngineTurnOffItem item = await control.TurnOffAsync(target, CancellationToken.None);
        if (item.Outcome is EngineTurnOffItem.TurnedOff or EngineTurnOffItem.Nothing)
        {
            seams.CardGuard.ForgetModelAt(target.Root);
        }

        return item;
    }

    private string? Busy()
    {
        try
        {
            return seams.FleetBusy();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // When the fleet's state cannot be read, nothing is turned off.
            logger.LogWarning(exception, "Could not tell whether a plan is running, so no engine is turned off after the machine switch.");
            return "the fleet could not tell whether a plan is running";
        }
    }
}
