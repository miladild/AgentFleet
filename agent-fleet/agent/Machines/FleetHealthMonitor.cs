using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace AgentFleet;

internal sealed record NodeHealthSnapshot(
    string Name,
    string Model,
    bool Reachable,
    bool ModelAvailable,
    bool Answers,
    DateTimeOffset CheckedAtUtc,
    string? Failure)
{
    /// <summary>The failure of a vision machine the owner turned off. Nothing was asked of it, so it is not a problem.</summary>
    public const string TurnedOffFailure = "turned_off";

    public bool Ready => Reachable && ModelAvailable && Answers;

    public bool TurnedOff => Failure == TurnedOffFailure;
}

/// <summary>The overall status /health reports. A machine turned off on purpose does not make the fleet degraded.</summary>
internal static class FleetHealthRollup
{
    public static string Status(IReadOnlyList<NodeHealthSnapshot> nodes, string fallbackName)
    {
        bool hubReady = nodes.Single(node => node.Name == fallbackName).Ready;
        bool allReady = nodes.Where(node => !node.TurnedOff).All(node => node.Ready);
        return hubReady ? (allReady ? "ok" : "degraded") : "unhealthy";
    }
}

internal sealed partial class FleetHealthMonitor
{
    public const string HttpClientName = "fleet-health";
    internal static readonly TimeSpan InferenceProbeInterval = TimeSpan.FromMinutes(5);
    internal static readonly TimeSpan InferenceProbeTimeout = TimeSpan.FromSeconds(120);

    private readonly FleetOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly MeasuringMachines? _measuringMachines;
    private readonly ConcurrentDictionary<string, NodeHealthSnapshot> _snapshots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset AtUtc, bool Answers, string? Failure)> _inference = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _probeLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, string Failure)> _coolingDown = new(StringComparer.Ordinal);

    public FleetHealthMonitor(FleetOptions options, IHttpClientFactory httpClientFactory, MeasuringMachines? measuringMachines = null)
    {
        _options = options;
        _httpClientFactory = httpClientFactory;
        _measuringMachines = measuringMachines;
    }

    public async Task<NodeHealthSnapshot> GetNodeAsync(
        string nodeName,
        CancellationToken cancellationToken = default,
        bool forceProbe = false,
        bool forceInferenceProbe = false)
    {
        // A request that started before a machine was removed from the config can still ask about it.
        if (!_options.TryGetNode(nodeName, out FleetNodeDefinition? node))
        {
            return new NodeHealthSnapshot(nodeName, string.Empty, false, false, false, DateTimeOffset.UtcNow, "not_configured");
        }

        // A turned-off vision machine is not contacted by anything, not even a forced probe, so it is answered before any cache or lock.
        if (node.IsTurnedOff)
        {
            return new NodeHealthSnapshot(node.Name, node.Model, Reachable: false, ModelAvailable: false, Answers: false, DateTimeOffset.UtcNow, NodeHealthSnapshot.TurnedOffFailure);
        }

        if (IsBeingMeasured(node, forceInferenceProbe))
        {
            return SnapshotWhileMeasured(node);
        }

        if (RestingSnapshot(node, forceInferenceProbe) is { } resting)
        {
            return resting;
        }

        if (!forceProbe && !forceInferenceProbe && TryGetFreshSnapshot(node.Name, out NodeHealthSnapshot? snapshot))
        {
            return snapshot;
        }

        return await ProbeUnderLockAsync(node, forceProbe, forceInferenceProbe, cancellationToken);
    }

    // One probe at a time per machine: a second request waits here and then reuses what the first one recorded.
    private async Task<NodeHealthSnapshot> ProbeUnderLockAsync(
        FleetNodeDefinition node, bool forceProbe, bool forceInferenceProbe, CancellationToken cancellationToken)
    {
        SemaphoreSlim probeLock = _probeLocks.GetOrAdd(node.Name, _ => new SemaphoreSlim(1, 1));
        await probeLock.WaitAsync(cancellationToken);
        try
        {
            return await ProbeIfStillNeededAsync(node, forceProbe, forceInferenceProbe, cancellationToken);
        }
        finally
        {
            probeLock.Release();
        }
    }

    /// <summary>
    /// The answer for a machine that just failed a real request (it timed out, or Ollama broke): it rests for a while even
    /// though its model list still answers, because otherwise every model call of a plan step would wait out the same
    /// timeout again. Null when the machine may be asked.
    /// </summary>
    private NodeHealthSnapshot? RestingSnapshot(FleetNodeDefinition node, bool forceInferenceProbe)
    {
        if (forceInferenceProbe || !_coolingDown.TryGetValue(node.Name, out (DateTimeOffset Until, string Failure) cooling))
        {
            return null;
        }

        if (cooling.Until > DateTimeOffset.UtcNow)
        {
            return new NodeHealthSnapshot(node.Name, node.Model, Reachable: false, ModelAvailable: false, Answers: false, DateTimeOffset.UtcNow, cooling.Failure);
        }

        _coolingDown.TryRemove(node.Name, out _);
        return null;
    }

    // Runs under the machine's probe lock: a request that waited for the lock may find the answer another one just recorded.
    private async Task<NodeHealthSnapshot> ProbeIfStillNeededAsync(FleetNodeDefinition node, bool forceProbe, bool forceInferenceProbe, CancellationToken cancellationToken)
    {
        if (IsBeingMeasured(node, forceInferenceProbe))
        {
            return SnapshotWhileMeasured(node);
        }

        if (!forceProbe && !forceInferenceProbe && TryGetFreshSnapshot(node.Name, out NodeHealthSnapshot? snapshot))
        {
            return snapshot;
        }

        NodeHealthSnapshot probedSnapshot = await ProbeAsync(node, forceInferenceProbe, cancellationToken);
        _snapshots[node.Name] = probedSnapshot;
        if (forceInferenceProbe && probedSnapshot.Ready) _coolingDown.TryRemove(node.Name, out _);
        return probedSnapshot;
    }

    public async Task<IReadOnlyList<NodeHealthSnapshot>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        Task<NodeHealthSnapshot>[] probes = _options.Nodes
            .Select(node => GetNodeAsync(node.Name, cancellationToken))
            .ToArray();

        return await Task.WhenAll(probes);
    }

    /// <summary>
    /// The last snapshot taken of a machine, whatever its age, without probing it. False when none has been taken yet.
    /// The background health check probes every machine once per cache period, so the snapshot is seldom older than that.
    /// </summary>
    public bool TryGetCachedNode(string nodeName, [NotNullWhen(true)] out NodeHealthSnapshot? snapshot)
    {
        if (_snapshots.TryGetValue(nodeName, out NodeHealthSnapshot? cached))
        {
            snapshot = cached;
            return true;
        }

        snapshot = null;
        return false;
    }

    /// <summary>Drops every cached result, so a machine whose address or model changed is probed afresh.</summary>
    public void Forget()
    {
        _snapshots.Clear();
        _inference.Clear();
        _coolingDown.Clear();
    }

    /// <summary>Takes a machine out of use for a while after a real request failed on it, whatever its probes say.</summary>
    public void CoolDown(string nodeName, string failure, TimeSpan duration)
    {
        MarkUnavailable(nodeName, failure);
        if (_options.TryGetNode(nodeName, out FleetNodeDefinition? node))
        {
            _coolingDown[node.Name] = (DateTimeOffset.UtcNow + duration, failure);
        }
    }

    public void MarkUnavailable(string nodeName, string failure)
    {
        if (!_options.TryGetNode(nodeName, out FleetNodeDefinition? node))
        {
            return;
        }

        _snapshots[node.Name] = new NodeHealthSnapshot(
            node.Name,
            node.Model,
            Reachable: false,
            ModelAvailable: false,
            Answers: false,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            Failure: failure);
        _inference.TryRemove(node.Name, out _);
    }

    /// <summary>A real response proves the configured model can answer without an extra generation request.</summary>
    public void MarkAnswered(string nodeName)
    {
        if (!_options.TryGetNode(nodeName, out FleetNodeDefinition? node)) return;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _coolingDown.TryRemove(node.Name, out _);
        _inference[node.Name] = (now, true, null);
        _snapshots[node.Name] = new NodeHealthSnapshot(node.Name, node.Model, true, true, true, now, null);
    }

    public void MarkInferenceFailed(string nodeName, string failure)
    {
        if (!_options.TryGetNode(nodeName, out FleetNodeDefinition? node)) return;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _inference[node.Name] = (now, false, failure);
        _snapshots[node.Name] = new NodeHealthSnapshot(node.Name, node.Model, true, true, false, now, failure);
    }

    private bool TryGetFreshSnapshot(string nodeName, [NotNullWhen(true)] out NodeHealthSnapshot? snapshot)
    {
        if (_snapshots.TryGetValue(nodeName, out NodeHealthSnapshot? cachedSnapshot) &&
            DateTimeOffset.UtcNow - cachedSnapshot.CheckedAtUtc <= _options.HealthCacheDuration)
        {
            snapshot = cachedSnapshot;
            return true;
        }

        snapshot = null;
        return false;
    }

    private static NodeHealthSnapshot Unavailable(FleetNodeDefinition node, string failure, bool reachable = false, bool modelAvailable = false) =>
        new(
            node.Name,
            node.Model,
            Reachable: reachable,
            ModelAvailable: modelAvailable,
            Answers: false,
            CheckedAtUtc: DateTimeOffset.UtcNow,
            Failure: failure);

    private sealed record OllamaTagsResponse(IReadOnlyList<OllamaModel>? Models);

    private sealed record OllamaModel(string? Name);
}
