using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet;

/// <summary>One machine's health as the probes saw it: whether it is reachable, has its model, answers a question, and why not when it failed.</summary>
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

    /// <summary>The note on a machine whose graphics card a model lab job has. The machine counts as ready: it is in use, not broken.</summary>
    public const string InUseByLabJob = "in use by the model lab";

    /// <summary>True when the machine is reachable, has its model and answered the question.</summary>
    public bool Ready => Reachable && ModelAvailable && Answers;

    /// <summary>True when the machine was turned off on purpose, so nothing is asked of it.</summary>
    public bool TurnedOff => Failure == TurnedOffFailure;
}

/// <summary>The overall status /health reports. A machine turned off on purpose does not make the fleet degraded.</summary>
internal static class FleetHealthRollup
{
    /// <summary>ok when every machine that is not turned off is ready, degraded when only the hub is ready, unhealthy when the hub is not.</summary>
    public static string Status(IReadOnlyList<NodeHealthSnapshot> nodes, string fallbackName)
    {
        bool hubReady = nodes.Single(node => node.Name == fallbackName).Ready;
        bool allReady = nodes.Where(node => !node.TurnedOff).All(node => node.Ready);
        return hubReady ? (allReady ? "ok" : "degraded") : "unhealthy";
    }
}

/// <summary>Probes the fleet's machines for health and keeps the latest result per machine, so a status check does not repeat a probe that is still fresh.</summary>
internal sealed partial class FleetHealthMonitor
{
    /// <summary>The name of the HTTP client that health probes use.</summary>
    public const string HttpClientName = "fleet-health";
    /// <summary>How long one machine's answer to the inference question is reused before the question is asked again.</summary>
    internal static readonly TimeSpan InferenceProbeInterval = TimeSpan.FromMinutes(5);
    /// <summary>How long the inference question may take before the machine counts as failed.</summary>
    internal static readonly TimeSpan InferenceProbeTimeout = TimeSpan.FromSeconds(120);

    private readonly FleetOptions _options;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly MeasuringMachines? _measuringMachines;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly GraphicsCardGuard? _cardGuard;
    private readonly ConcurrentDictionary<string, NodeHealthSnapshot> _snapshots = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset AtUtc, bool Answers, string? Failure)> _inference = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _probeLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (DateTimeOffset Until, string Failure)> _coolingDown = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, NodeDiagnosis> _diagnoses = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates the monitor from the fleet settings, the HTTP client factory and, when present, the measurement tracker, a clock (the
    /// system clock by default), a logger (which then says when a Junie Local or Strata machine's model is loaded or unloaded) and the graphics-card
    /// guard (when present, the question that makes a one-model engine load its model is not asked while an Ollama model holds the card).
    /// </summary>
    public FleetHealthMonitor(FleetOptions options, IHttpClientFactory httpClientFactory, MeasuringMachines? measuringMachines = null, TimeProvider? time = null,
        ILogger<FleetHealthMonitor>? logger = null, GraphicsCardGuard? cardGuard = null)
    {
        _options = options;
        _httpClientFactory = httpClientFactory;
        _measuringMachines = measuringMachines;
        _time = time ?? TimeProvider.System;
        _logger = (ILogger?)logger ?? NullLogger.Instance;
        _cardGuard = cardGuard;
    }

    /// <summary>The health of one machine. A fresh cached result is returned when there is one; otherwise the machine is probed, one probe at a time per machine.</summary>
    public async Task<NodeHealthSnapshot> GetNodeAsync(
        string nodeName,
        CancellationToken cancellationToken = default,
        bool forceProbe = false,
        bool forceInferenceProbe = false)
    {
        // A request that started before a machine was removed from the config can still ask about it.
        if (!_options.TryGetNode(nodeName, out FleetNodeDefinition? node))
        {
            return new NodeHealthSnapshot(nodeName, string.Empty, false, false, false, _time.GetUtcNow(), "not_configured");
        }

        // A turned-off vision machine is not contacted by anything, not even a forced probe, so it is answered before any cache or lock.
        if (node.IsTurnedOff)
        {
            return new NodeHealthSnapshot(node.Name, node.Model, Reachable: false, ModelAvailable: false, Answers: false, _time.GetUtcNow(), NodeHealthSnapshot.TurnedOffFailure);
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
        // A request does not wait out a slow or hanging check that is already running: the last known answer serves it.
        if (!forceProbe && !forceInferenceProbe && probeLock.CurrentCount == 0 && TryGetCachedNode(node.Name, out NodeHealthSnapshot? last))
        {
            return last;
        }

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

        if (cooling.Until > _time.GetUtcNow())
        {
            return new NodeHealthSnapshot(node.Name, node.Model, Reachable: false, ModelAvailable: false, Answers: false, _time.GetUtcNow(), cooling.Failure);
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

    /// <summary>The health of every configured machine, probed in parallel.</summary>
    public async Task<IReadOnlyList<NodeHealthSnapshot>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        Task<NodeHealthSnapshot>[] probes = [.. _options.Nodes.Select(node => GetNodeAsync(node.Name, cancellationToken))];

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
        _diagnoses.Clear();
        ForgetEngineStates();
    }

    /// <summary>Why the background health check last found a machine down. False when it has nothing against it.</summary>
    public bool TryGetDiagnosis(string nodeName, [NotNullWhen(true)] out NodeDiagnosis? diagnosis) => _diagnoses.TryGetValue(nodeName, out diagnosis);

    /// <summary>Records why a machine is down.</summary>
    public void SetDiagnosis(string nodeName, NodeDiagnosis diagnosis) => _diagnoses[nodeName] = diagnosis;

    /// <summary>Forgets why a machine was down.</summary>
    public void ClearDiagnosis(string nodeName) => _diagnoses.TryRemove(nodeName, out _);

    /// <summary>Takes a machine out of use for a while after a real request failed on it, whatever its probes say.</summary>
    public void CoolDown(string nodeName, string failure, TimeSpan duration)
    {
        MarkUnavailable(nodeName, failure);
        if (_options.TryGetNode(nodeName, out FleetNodeDefinition? node))
        {
            _coolingDown[node.Name] = (_time.GetUtcNow() + duration, failure);
        }
    }

    /// <summary>Records that a machine failed with the given reason, without probing it.</summary>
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
            CheckedAtUtc: _time.GetUtcNow(),
            Failure: failure);
        _inference.TryRemove(node.Name, out _);
    }

    /// <summary>A real response proves the configured model can answer without an extra generation request.</summary>
    public void MarkAnswered(string nodeName)
    {
        if (!_options.TryGetNode(nodeName, out FleetNodeDefinition? node)) return;
        DateTimeOffset now = _time.GetUtcNow();
        _coolingDown.TryRemove(node.Name, out _);
        _inference[node.Name] = (now, true, null);
        _snapshots[node.Name] = new NodeHealthSnapshot(node.Name, node.Model, true, true, true, now, null);
    }

    /// <summary>Records that a real inference request to a machine failed with the given reason.</summary>
    public void MarkInferenceFailed(string nodeName, string failure)
    {
        if (!_options.TryGetNode(nodeName, out FleetNodeDefinition? node)) return;
        DateTimeOffset now = _time.GetUtcNow();
        _inference[node.Name] = (now, false, failure);
        _snapshots[node.Name] = new NodeHealthSnapshot(node.Name, node.Model, true, true, false, now, failure);
    }

    private bool TryGetFreshSnapshot(string nodeName, [NotNullWhen(true)] out NodeHealthSnapshot? snapshot)
    {
        if (_snapshots.TryGetValue(nodeName, out NodeHealthSnapshot? cachedSnapshot) &&
            _time.GetUtcNow() - cachedSnapshot.CheckedAtUtc <= _options.HealthCacheDuration)
        {
            snapshot = cachedSnapshot;
            return true;
        }

        snapshot = null;
        return false;
    }

    private NodeHealthSnapshot Unavailable(FleetNodeDefinition node, string failure, bool reachable = false, bool modelAvailable = false) =>
        new(
            node.Name,
            node.Model,
            Reachable: reachable,
            ModelAvailable: modelAvailable,
            Answers: false,
            CheckedAtUtc: _time.GetUtcNow(),
            Failure: failure);

    private sealed record OllamaTagsResponse(IReadOnlyList<OllamaModel>? Models);

    private sealed record OllamaModel(string? Name);
}
