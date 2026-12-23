namespace AgentFleet;

/// <summary>
/// What every machine's client shares: the context window fitter, the context length a machine uses when its config names none, the
/// loggers, and the guard that keeps an Ollama model and a one-model engine off the same graphics card (none: no guard).
/// </summary>
internal sealed record FleetNodeClientDefaults(
    IContextWindowFitter ContextFitter,
    int DefaultContextLength,
    ILoggerFactory LoggerFactory,
    GraphicsCardGuard? CardGuard = null);
