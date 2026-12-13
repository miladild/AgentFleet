using System.Collections.Concurrent;
using System.Net;

namespace AgentFleet;

/// <summary>
/// Keeps every node's health snapshot fresh proactively, in the background - rather
/// than only ever probing lazily when a chat request happens to route to that node, or
/// when someone has the web UI's status panel open polling /api/fleet-status. Without
/// this, a node coming back online (a Wi-Fi worker can flap between reachable/unreachable
/// throughout normal operation) might not be reflected anywhere until something else
/// incidentally triggers a probe - which could be indefinitely, if nothing does.
///
/// Polls at the same cadence as FleetOptions.HealthCacheDuration, so any consumer
/// reading a cached snapshot is never looking at data older than one poll interval -
/// the cache is always warm from this service's own writes, not from whoever happened
/// to ask last.
///
/// Also tracks which local address this machine uses to reach each node. Workers
/// commonly firewall Ollama to the hub's address only, and a DHCP change on the hub
/// then makes every probe time out while SSH (usually open to the whole subnet) keeps
/// working - a real incident here. Logging the address and any change to it makes that
/// failure name itself instead of looking like a dead node.
///
/// A machine that is down is diagnosed and, where this computer's side allows it, reached again (see NodeRecovery). Each
/// machine is checked on its own, so one that hangs does not delay the others; nodes that share a model server take turns.
/// </summary>
internal sealed class FleetHealthBackgroundService : BackgroundService
{
    private readonly FleetHealthMonitor _healthMonitor;
    private readonly FleetOptions _options;
    private readonly NodeRecovery _recovery;
    private readonly ILogger<FleetHealthBackgroundService> _logger;
    private readonly NetworkChecks _network = new();
    private readonly ConcurrentDictionary<string, bool> _lastReady = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _lastSourceAddress = new(StringComparer.Ordinal);
    // The check under way for each model server, so a slow one is not started again on top of itself.
    private readonly Dictionary<Uri, Task> _checks = [];

    /// <summary>Creates the background service from the health monitor, the fleet settings and the recovery step.</summary>
    public FleetHealthBackgroundService(
        FleetHealthMonitor healthMonitor,
        FleetOptions options,
        NodeRecovery recovery,
        ILogger<FleetHealthBackgroundService> logger)
    {
        _healthMonitor = healthMonitor;
        _options = options;
        _recovery = recovery;
        _logger = logger;
    }

    /// <summary>The background loop: checks every machine once per health-cache period until the host stops.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_options.HealthCacheDuration);
        try
        {
            do
            {
                StartChecks(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        finally
        {
            await Task.WhenAll(_checks.Values).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>The machines a background probe visits. A turned-off vision machine is left out before any DNS or UDP lookup.</summary>
    internal static IReadOnlyList<FleetNodeDefinition> MachinesToProbe(IEnumerable<FleetNodeDefinition> nodes) =>
        [.. nodes.Where(node => !node.IsTurnedOff)];

    private void StartChecks(CancellationToken cancellationToken)
    {
        foreach (IGrouping<Uri, FleetNodeDefinition> server in MachinesToProbe(_options.Nodes).GroupBy(node => node.OllamaRoot))
        {
            if (!_checks.TryGetValue(server.Key, out Task? running) || running.IsCompleted)
            {
                FleetNodeDefinition[] nodes = [.. server];
                _checks[server.Key] = Task.Run(() => CheckAsync(nodes, cancellationToken), cancellationToken);
            }
        }
    }

    private async Task CheckAsync(IReadOnlyList<FleetNodeDefinition> nodes, CancellationToken cancellationToken)
    {
        foreach (FleetNodeDefinition node in nodes)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                string? sourceAddress = await ResolveSourceAddressAsync(node, cancellationToken);
                TrackSourceAddress(node.Name, sourceAddress);

                NodeHealthSnapshot snapshot = await _healthMonitor.GetNodeAsync(
                    node.Name,
                    cancellationToken,
                    forceProbe: true);
                LogTransition(node.Name, snapshot, sourceAddress);
                await _recovery.AfterProbeAsync(node, snapshot, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "Background health probe for {NodeName} failed unexpectedly.", node.Name);
            }
        }
    }

    // Loopback machines (this computer talking to itself) have no address worth reporting.
    private async Task<string?> ResolveSourceAddressAsync(FleetNodeDefinition node, CancellationToken cancellationToken)
    {
        IPAddress[] targets = await _network.ResolveAsync(node.OpenAiEndpoint.DnsSafeHost, cancellationToken);
        IPAddress? target = targets.FirstOrDefault(address => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            ?? targets.FirstOrDefault();
        return target is null ? null : _network.SourceAddress(target, node.OpenAiEndpoint.Port);
    }

    private void TrackSourceAddress(string nodeName, string? sourceAddress)
    {
        if (sourceAddress is null)
        {
            return;
        }

        if (_lastSourceAddress.TryGetValue(nodeName, out string? previous) && previous != sourceAddress)
        {
            _logger.LogWarning(
                "This machine's address toward {NodeName} changed from {OldAddress} to {NewAddress}. " +
                "If that node's firewall only allows the old address, requests will time out until its rule is updated.",
                nodeName,
                previous,
                sourceAddress);
        }

        _lastSourceAddress[nodeName] = sourceAddress;
    }

    private void LogTransition(string nodeName, NodeHealthSnapshot snapshot, string? sourceAddress)
    {
        bool isFirstObservation = !_lastReady.TryGetValue(nodeName, out bool previouslyReady);
        _lastReady[nodeName] = snapshot.Ready;

        // The first probe of each node ever has no prior state to compare against -
        // treat that as a baseline, not a transition, so startup doesn't log every
        // node as if it just changed.
        if (isFirstObservation || previouslyReady == snapshot.Ready)
        {
            return;
        }

        if (snapshot.Ready)
        {
            _logger.LogInformation("Fleet node {NodeName} is back online.", nodeName);
        }
        else
        {
            _logger.LogWarning(
                "Fleet node {NodeName} went offline ({Failure}), probing from {SourceAddress}.",
                nodeName,
                snapshot.Failure ?? "unknown",
                sourceAddress ?? "local");
        }
    }
}
