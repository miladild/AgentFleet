namespace AgentFleet;

/// <summary>What the fleet does with the engines (Ollama, Magnitude, Junie Local, Strata) its machines run on.</summary>
/// <param name="TurnOffUnused">
/// After a save that switches a machine to another engine or address, turn off the engines that machine no longer uses, so the
/// engine just chosen has the machine's graphics memory to itself. On unless the file sets it to false.
/// </param>
internal sealed record FleetEnginesConfig(bool TurnOffUnused = true);
