namespace AgentFleet;

/// <summary>What every machine's client shares: the context window fitter, the context length a machine uses when its config names none, and the loggers.</summary>
internal sealed record FleetNodeClientDefaults(
    IContextWindowFitter ContextFitter,
    int DefaultContextLength,
    ILoggerFactory LoggerFactory);
