namespace AgentFleet;

/// <summary>
/// What the setup checklist probes machines with: the configured machines, their health monitor and the HTTP clients for Ollama, and
/// where Ollama keeps its model files on this computer (read when a check is made; none: the files are not looked at).
/// </summary>
internal sealed record FleetSetupProbes(
    FleetOptions Fleet,
    FleetHealthMonitor Health,
    IHttpClientFactory HttpClients,
    Func<string?>? OllamaModelsFolder = null);
