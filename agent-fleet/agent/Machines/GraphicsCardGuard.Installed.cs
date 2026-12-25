namespace AgentFleet;

/// <summary>
/// The one-model engines that run on this computer although no machine names them. They hold the same graphics card, so they are asked off it
/// like the listed ones before another engine, an Ollama or a lab job there takes it.
/// </summary>
internal sealed partial class GraphicsCardGuard
{
    /// <summary>
    /// Finds the engines that are installed and listening on this computer now. It is asked at every check, because such an engine can be
    /// started at any time, so it must be cheap when there is none. Not set: none, so a guard in a test never contacts a real one.
    /// </summary>
    public Func<IReadOnlyList<FleetNodeDefinition>> Installed { get; init; } = () => [];

    private IReadOnlyList<KnownEngine> InstalledOn(Uri address) =>
        OllamaAddress.IsThisMachine(address) ? [.. Installed().Select(engine => new KnownEngine(engine))] : [];
}
