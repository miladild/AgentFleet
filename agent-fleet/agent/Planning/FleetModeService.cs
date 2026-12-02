namespace AgentFleet;

/// <summary>How much of the fleet's workload the hub takes on: the daytime default or the night setting.</summary>
internal enum FleetMode
{
    /// <summary>Default. Hub is reserved for genuinely complex/architecture work,
    /// protecting its GPU for the user's own foreground use (daytime).</summary>
    Conservative,

    /// <summary>Hub also takes ordinary chat and unpinned plan steps, making use of its GPU
    /// headroom when the user isn't actively using it (night).</summary>
    Aggressive
}

/// <summary>
/// Runtime-mutable toggle for how much of the fleet's workload the hub takes on.
/// Persisted through FleetConfigStore (fleet.config.json), so the choice
/// survives a service restart.
/// </summary>
internal sealed class FleetModeService
{
    private readonly FleetConfigStore _configStore;
    private volatile FleetMode _mode;

    /// <summary>Starts in the mode the config file holds, or in Conservative when the stored value is not a known mode.</summary>
    public FleetModeService(FleetConfigStore configStore)
    {
        _configStore = configStore;
        _mode = Enum.TryParse(configStore.Current.Mode, ignoreCase: true, out FleetMode parsed)
            ? parsed
            : FleetMode.Conservative;
    }

    /// <summary>The mode in effect now.</summary>
    public FleetMode Mode => _mode;

    /// <summary>Changes the mode now and saves it to the config file.</summary>
    public void SetMode(FleetMode mode)
    {
        _mode = mode;
        _configStore.UpdateMode(mode.ToString().ToLowerInvariant());
    }
}
