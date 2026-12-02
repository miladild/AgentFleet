namespace AgentFleet;

/// <summary>The saved configuration the config endpoints read and save, the fleet options they check against, and the default context length the host read at startup.</summary>
internal sealed record FleetConfigSource(FleetConfigStore Store, FleetOptions Options, int DefaultContextLength);
