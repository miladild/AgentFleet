using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace AgentFleet;

/// <summary>
/// What a Junie Local or Strata machine says about its model (unloaded, loading, loaded, busy), read from its status beside its model list,
/// and the warm-up that loads an unloaded model before work needs it. The status never changes a machine's health snapshot: it is
/// extra knowledge, and a machine whose status cannot be read is checked exactly as it was without it.
/// </summary>
internal sealed partial class FleetHealthMonitor
{
    /// <summary>
    /// The least time between two routine reads of a Junie Local or Strata machine's status (the read each health check makes beside the
    /// model list). A check that comes sooner than this after the last read goes on with that state. Zero reads at every check, which
    /// is as often as the checks run (FLEET_HEALTH_CACHE_SECONDS, 10 seconds by default). A read that a decision rests on (the forced
    /// question, a warm-up) is always made at that moment, whatever this says.
    /// </summary>
    internal static readonly TimeSpan EngineStatusInterval = TimeSpan.Zero;

    /// <summary>How long a state that was read is given by <see cref="TryGetEngineState"/>; an older one counts as not known.</summary>
    internal static readonly TimeSpan EngineStateLifetime = TimeSpan.FromSeconds(60);

    // The pause before the forced question is asked again of a Junie Local or Strata machine that turned it away (503 or 429), when the answer
    // names none, and the least and most it may name. Short, because the question's own limit (InferenceProbeTimeout) bounds the whole wait.
    private static readonly TimeSpan QuestionPause = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShortestQuestionPause = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LongestQuestionPause = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, EngineState> _engineStates = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _modelPhases = new(StringComparer.Ordinal);
    private readonly object _engineGate = new();
    private Func<TimeSpan, CancellationToken, Task>? _pause;

    /// <summary>
    /// Waits between two asks of the forced question to a Junie Local or Strata machine that turned the first away. A test replaces it, so that
    /// no test waits for real; by default it waits on the monitor's clock.
    /// </summary>
    internal Func<TimeSpan, CancellationToken, Task> PauseAsync
    {
        get => _pause ?? ((delay, cancellationToken) => Task.Delay(delay, _time, cancellationToken));
        set => _pause = value;
    }

    /// <summary>
    /// What a Junie Local or Strata machine's model was doing when its status was last read. False when the machine has no state: it is not a
    /// Junie Local or Strata machine, its status has not been read or cannot be, or the last read is older than a minute.
    /// </summary>
    /// <param name="nodeName">The machine's name.</param>
    /// <param name="state">The state when there is one.</param>
    public bool TryGetEngineState(string nodeName, [NotNullWhen(true)] out EngineState? state)
    {
        if (_engineStates.TryGetValue(nodeName, out EngineState? stored))
        {
            TimeSpan age = _time.GetUtcNow() - stored.ReadAtUtc;
            if (age >= TimeSpan.Zero && age <= EngineStateLifetime)
            {
                state = stored;
                return true;
            }
        }

        state = null;
        return false;
    }

    /// <summary>The name of the engine a machine runs on, for a message.</summary>
    /// <param name="nodeName">The machine's name.</param>
    public string EngineNameOf(string nodeName) =>
        _options.TryGetNode(nodeName, out FleetNodeDefinition? node) ? NodeApi.LabelOf(node.Api) : "The engine";

    /// <summary>
    /// Reads a Junie Local or Strata machine's status now and keeps what it says. Null when it cannot be read; the machine then has no state.
    /// The read is limited to the health probe timeout and never throws except when the caller cancels, so a check that makes it
    /// goes on whatever the status does. It does not touch the machine's health snapshot.
    /// </summary>
    /// <param name="client">The client the machine is asked through.</param>
    /// <param name="node">The machine.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    internal async Task<EngineState?> ReadEngineStateAsync(HttpClient client, FleetNodeDefinition node, CancellationToken cancellationToken)
    {
        EngineState? state = null;
        try
        {
            using var timeout = new CancellationTokenSource(_options.HealthProbeTimeout, _time);
            using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            state = await EngineStatus.ReadAsync(client, node, _time.GetUtcNow(), limited.Token);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Whatever went wrong (a version with no status, a timeout, an answer that is not a status) leaves the machine without a state.
        }

        KeepEngineState(node.Name, state);
        return state;
    }

    /// <summary>
    /// Loads a Junie Local or Strata machine's model ahead of work that will need it. When the machine's status, read now, says no model is
    /// loaded (or does not say), the machine is asked its forced health question, which makes the server load the model, and the
    /// answer is ignored. Nothing happens for another engine, a machine turned off, a model that is loaded, loading or busy, or a
    /// status that cannot be read. The wait for the model never makes the machine look down: the question has the long
    /// limit of a forced check, and the machine's last result stands until the question has been answered.
    /// </summary>
    /// <param name="nodeName">The machine's name.</param>
    /// <param name="cancellationToken">Cancels the warm-up.</param>
    public async Task WarmAsync(string nodeName, CancellationToken cancellationToken = default)
    {
        if (!_options.TryGetNode(nodeName, out FleetNodeDefinition? node) || !node.ReportsActivity || node.IsTurnedOff)
        {
            return;
        }

        HttpClient client = _httpClientFactory.CreateClient(HttpClientName);
        if (await ReadEngineStateAsync(client, node, cancellationToken) is not { Activity: EngineActivity.Unloaded or EngineActivity.Unknown })
        {
            return;
        }

        _logger.LogInformation("{Engine} on {Node}: loading the model ahead of the work that needs it.", EngineNameOf(node.Name), node.Name);
        _ = await GetNodeAsync(node.Name, cancellationToken, forceProbe: true, forceInferenceProbe: true);
    }

    // Sends the forced question. Junie Local and Strata turn a request away at once with 503 (or 429) while the model loads or a setting is
    // applied, and answer one that comes when they are ready; so for them the question is asked again after a short pause until it gets
    // any other answer, or until the question's own limit (the token) runs out, which the caller records as inference_timeout. A
    // machine that is only loading is not reported as failed. Every other engine's answer is taken as it comes. Nothing of an
    // answer is kept or logged here but its status.
    private async Task<HttpResponseMessage> SendQuestionAsync(HttpClient client, FleetNodeDefinition node, HttpRequestMessage first,
        string? modelId, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await SendWithCardAsync(client, node, first, cancellationToken);
        while (node.ReportsActivity && response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests)
        {
            string? header = response.Headers.TryGetValues("Retry-After", out IEnumerable<string>? values) ? values.FirstOrDefault() : null;
            TimeSpan pause = RetryAfter.Delay(header, _time.GetUtcNow(), QuestionPause, ShortestQuestionPause, LongestQuestionPause);
            response.Dispose();
            await PauseAsync(pause, cancellationToken);

            // A request is sent once: the question is built again for each ask. The card is looked at again before each one, since the
            // wait can be long and another model may have come onto it meanwhile.
            using HttpRequestMessage again = OpenAiProbeRequest(node, modelId);
            response = await SendWithCardAsync(client, node, again, cancellationToken);
        }

        return response;
    }

    // The question makes a one-model engine load its model, and that must not happen while another model on the same computer holds
    // the graphics card. This clears the card (see GraphicsCardGuard) and sends the question; when a model will not
    // leave it answers with a 409 of its own, so the question is recorded as failed (inference_http_409) and nothing is sent.
    private async Task<HttpResponseMessage> SendWithCardAsync(HttpClient client, FleetNodeDefinition node, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!node.HoldsOneModel || _cardGuard is not { } cardGuard)
        {
            return await client.SendAsync(request, cancellationToken);
        }

        using CardLease lease = await cardGuard.ForEngineAsync(node.OpenAiEndpoint, cancellationToken);
        CardVerdict verdict = lease.Verdict;
        if (verdict.Unloaded.Count > 0)
        {
            _logger.LogWarning("Unloaded {Models} on the computer of {Node} so that the engine has the graphics card to itself.",
                string.Join(", ", verdict.Unloaded), node.Name);
        }

        if (verdict.Clear)
        {
            return await client.SendAsync(request, cancellationToken);
        }

        _logger.Log(verdict.HeldByLabJob ? LogLevel.Information : LogLevel.Error, "Not asking {Node} its health question: {Reason}", node.Name, verdict.Reason);
        return new HttpResponseMessage(HttpStatusCode.Conflict) { RequestMessage = request };
    }

    // Drops every machine's state and what its model was last seen doing, so the next reading of each is a first one.
    private void ForgetEngineStates()
    {
        lock (_engineGate)
        {
            _engineStates.Clear();
            _modelPhases.Clear();
        }
    }

    // Whether the routine read of a machine's status is due: there is no state, or the last one is as old as the interval or older.
    private bool EngineStatusIsDue(string nodeName)
    {
        if (!_engineStates.TryGetValue(nodeName, out EngineState? last))
        {
            return true;
        }

        TimeSpan age = _time.GetUtcNow() - last.ReadAtUtc;
        return age < TimeSpan.Zero || age >= EngineStatusInterval;
    }

    // Keeps what a read found, or forgets the machine's state when it found nothing, and logs a change of what the model is doing once.
    // The first reading of a machine says nothing: it only sets what the later ones are compared with, and a read that found nothing
    // leaves that as it was, so a change that happened while the status could not be read is still logged.
    private void KeepEngineState(string nodeName, EngineState? state)
    {
        string? changedTo = null;
        lock (_engineGate)
        {
            if (state is null)
            {
                _engineStates.TryRemove(nodeName, out _);
                return;
            }

            // Two reads can finish out of order: the one that started later is the one to keep.
            if (_engineStates.TryGetValue(nodeName, out EngineState? before) && before.ReadAtUtc > state.ReadAtUtc)
            {
                return;
            }

            _engineStates[nodeName] = state;
            if (ModelPhase(state.Activity) is { } phase)
            {
                if (_modelPhases.TryGetValue(nodeName, out string? was) && was != phase)
                {
                    changedTo = phase;
                }

                _modelPhases[nodeName] = phase;
            }
        }

        if (changedTo is not null)
        {
            _logger.LogInformation("{Engine} on {Node}: model {Phase}", EngineNameOf(nodeName), nodeName, changedTo);
        }
    }

    // The word the log uses for what the model is doing: a model that is busy or idle is loaded. Null when the status did not say.
    private static string? ModelPhase(EngineActivity activity) => activity switch
    {
        EngineActivity.Unloaded => "unloaded",
        EngineActivity.Loading => "loading",
        EngineActivity.Idle or EngineActivity.Busy => "loaded",
        _ => null
    };
}
