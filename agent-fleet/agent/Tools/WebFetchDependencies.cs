using System.Net;

namespace AgentFleet;

/// <summary>What one web_fetch needs besides the address: the policy config, the log, and the name lookup and connection factory.</summary>
internal sealed record WebFetchDependencies(
    FleetConfig Config,
    ILogger Logger,
    Func<string, CancellationToken, Task<IPAddress[]>> Resolve,
    Func<Uri, IReadOnlyList<IPAddress>, HttpMessageHandler> HandlerFactory);
