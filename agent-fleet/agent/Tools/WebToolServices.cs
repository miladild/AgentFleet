namespace AgentFleet;

/// <summary>What the web tools are built from: the fleet configuration, the HTTP client factory and the logger factory.</summary>
internal sealed record WebToolServices(FleetConfigStore Config, IHttpClientFactory HttpClients, ILoggerFactory LoggerFactory);
