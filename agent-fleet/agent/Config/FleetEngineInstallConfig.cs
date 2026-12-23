namespace AgentFleet;

/// <summary>
/// Whether inference engines may be installed on, and removed from, one machine by the fleet (see docs/engines.md). Off unless
/// the config file turns it on: a save from the web UI keeps the block as it is and cannot add or change it.
/// </summary>
/// <param name="Enabled">True to allow installs and uninstalls on this machine.</param>
internal sealed record FleetEngineInstallConfig(bool Enabled = false);
