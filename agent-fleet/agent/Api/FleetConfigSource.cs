namespace AgentFleet;

/// <summary>
/// The saved configuration the config endpoints read and save, the fleet options they check against, the default context
/// length the host read at startup, and the plan-run limits the environment set at startup (what a limit left out of the
/// config falls back to). Without environment settings every such limit falls back to its built-in default.
/// </summary>
internal sealed record FleetConfigSource(FleetConfigStore Store, FleetOptions Options, int DefaultContextLength, FleetSettings? Environment = null)
{
    /// <summary>The plan-run limits the saved config gives now, each with its source.</summary>
    public PlanLimits Limits => PlanLimits.Resolve(Store.Current.Limits, Environment ?? FleetSettings.Defaults);
}
