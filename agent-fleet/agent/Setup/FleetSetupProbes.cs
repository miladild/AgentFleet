namespace AgentFleet;

/// <summary>What the setup checklist probes machines with: the configured machines, their health monitor and the HTTP clients for Ollama.</summary>
internal sealed record FleetSetupProbes(FleetOptions Fleet, FleetHealthMonitor Health, IHttpClientFactory HttpClients);
