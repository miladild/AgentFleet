using System.Net;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Asking one machine whether it is up, has its model and answers a question, and what Ollama says is loaded on it.
/// </summary>
internal sealed partial class FleetHealthMonitor
{
    // Asks one machine whether it is up, has its model and answers a question, and records what it found.
    private async Task<NodeHealthSnapshot> ProbeAsync(FleetNodeDefinition node, bool forceInferenceProbe, CancellationToken cancellationToken)
    {
        using var probeCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeCancellation.CancelAfter(_options.HealthProbeTimeout);
        var progress = new ProbeProgress();

        try
        {
            HttpClient client = _httpClientFactory.CreateClient(HttpClientName);
            return await ProbeListedModelAsync(new ProbeTarget(client, node, forceInferenceProbe), progress, probeCancellation.Token, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            string failure = progress.InferenceStarted ? "inference_timeout" : "timeout";
            RecordProbeFailure(node, progress, failure);
            return Unavailable(node, failure, reachable: progress.InferenceStarted, modelAvailable: progress.ModelListed);
        }
        catch (HttpRequestException)
        {
            RecordProbeFailure(node, progress, "unreachable");
            return Unavailable(node, "unreachable", modelAvailable: progress.ModelListed);
        }
        catch (JsonException)
        {
            string failure = progress.InferenceStarted ? "inference_invalid_response" : "invalid_response";
            RecordProbeFailure(node, progress, failure);
            return Unavailable(node, failure, reachable: true, modelAvailable: progress.ModelListed);
        }
    }

    private async Task<NodeHealthSnapshot> ProbeListedModelAsync(
        ProbeTarget target,
        ProbeProgress progress,
        CancellationToken probeToken,
        CancellationToken cancellationToken)
    {
        (HttpClient client, FleetNodeDefinition node, bool forceInferenceProbe) = target;
        // Magnitude, Junie Local and Strata have no Ollama tags call: their model list is the OpenAI-compatible one (which Magnitude also
        // answers with 404 while it starts), and it answers at once even while Junie Local has no model loaded.
        using HttpRequestMessage listRequest = NodeApi.WithKey(
            new HttpRequestMessage(HttpMethod.Get, node.HoldsOneModel ? node.ModelsEndpoint : node.TagsEndpoint), node.Api);
        using HttpResponseMessage response = await client.SendAsync(listRequest, probeToken);
        if (!response.IsSuccessStatusCode)
        {
            _inference.TryRemove(node.Name, out _);
            bool refused = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
            return Unavailable(node, refused ? "unauthorized" : "http_error", reachable: true);
        }

        if (node.HoldsOneModel)
        {
            IReadOnlyList<EngineModels.Entry> listed = EngineModels.Parse(
                await response.Content.ReadFromJsonAsync<EngineModels.ModelsReply>(cancellationToken: probeToken));

            // Strata lists nothing while its engine has stopped by itself; it starts it again on the next request, so that is not a missing model.
            progress.ModelListed = listed.Any(entry => EngineModels.Matches(entry, node.Model)) || (node.IsStrata && listed.Count == 0);
            progress.ModelId = EngineModels.IdFor(node.Model, listed);

            // Junie Local and Strata also say whether its model is loaded, loading or busy. It is read for what it tells and does not change the result
            // of the check. A forced check reads it where it decides whether to ask the question (ProbeInferenceAsync), so not twice.
            if (node.ReportsActivity && !forceInferenceProbe && EngineStatusIsDue(node.Name))
            {
                await ReadEngineStateAsync(client, node, cancellationToken);
            }
        }
        else
        {
            OllamaTagsResponse? tags = await response.Content.ReadFromJsonAsync<OllamaTagsResponse>(cancellationToken: probeToken);
            progress.ModelListed = ListsModel(tags, node);
        }

        if (!progress.ModelListed)
        {
            _inference.TryRemove(node.Name, out _);
            return new NodeHealthSnapshot(node.Name, node.Model, true, false, false, _time.GetUtcNow(), "model_missing");
        }

        return await ProbeInferenceAsync(client, node, forceInferenceProbe, progress, cancellationToken);
    }

    private void RecordProbeFailure(FleetNodeDefinition node, ProbeProgress progress, string failure)
    {
        if (progress.InferenceStarted)
        {
            _inference[node.Name] = (_time.GetUtcNow(), false, failure);
        }
        else
        {
            _inference.TryRemove(node.Name, out _);
        }
    }

    // How far a probe got, so that a failure is recorded as the step it happened in, and the id a one-model server lists the model under.
    private sealed class ProbeProgress
    {
        public bool InferenceStarted { get; set; }
        public bool ModelListed { get; set; }
        public string? ModelId { get; set; }
    }

    // The inference question, unless a recent answer or a measurement already says what it would: then the machine's known state is used.
    private async Task<NodeHealthSnapshot> ProbeInferenceAsync(HttpClient client, FleetNodeDefinition node, bool forceInferenceProbe,
        ProbeProgress progress, CancellationToken cancellationToken)
    {
        DateTimeOffset now = _time.GetUtcNow();
        if (IsHeldByLabJob(node))
        {
            return InUseByLabJob(node);
        }

        NodeHealthSnapshot? measuredOrRecent = MeasuredOrRecentSnapshot(node, forceInferenceProbe, now);
        if (measuredOrRecent is not null)
        {
            return measuredOrRecent;
        }

        // An Ollama on the same computer as a Strata server: a routine question would have Strata unload its model just to ask.
        if (!forceInferenceProbe && !node.HoldsOneModel && _cardGuard?.HasEngineBeside(node.OpenAiEndpoint) == true)
        {
            return TakenToAnswer(node, now);
        }

        // Such an engine holds a question behind the request it is running, so asking a gateway that is busy would wait for that request,
        // could outlast the question's limit and would report a machine that is working as down. Its status, read just now (the
        // stored one may be some seconds old), says whether it is busy: then it is answering, which is what the question would show.
        if (forceInferenceProbe && node.ReportsActivity && await ReadEngineStateAsync(client, node, cancellationToken) is { Activity: EngineActivity.Busy })
        {
            return TakenToAnswer(node, _time.GetUtcNow());
        }

        using var inferenceCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        inferenceCancellation.CancelAfter(InferenceProbeTimeout);
        using HttpRequestMessage? request = await InferenceProbeRequestAsync(client, node, forceInferenceProbe, inferenceCancellation.Token, progress.ModelId);
        if (IsBeingMeasured(node, forceInferenceProbe))
        {
            return SnapshotWhileMeasured(node);
        }

        if (request is null)
        {
            // Loading this model just to ask is not worth it (another model is working on this machine, or this is the hub's model: see
            // InferenceProbeRequestAsync): the node is taken to answer until a real request or a forced probe says it does not.
            return TakenToAnswer(node, now);
        }

        progress.InferenceStarted = true;
        return await SendInferenceAsync(client, node, request, progress.ModelId, inferenceCancellation.Token);
    }

    // The record a question that was answered leaves, for a machine that is taken to answer without being asked.
    private NodeHealthSnapshot TakenToAnswer(FleetNodeDefinition node, DateTimeOffset at)
    {
        _inference[node.Name] = (at, true, null);
        return new NodeHealthSnapshot(node.Name, node.Model, true, true, true, at, null);
    }

    // A model lab job has the graphics card of the machine's computer for as long as it runs, so the machine is asked nothing. It is in use,
    // as while it is measured, and nothing is recorded: the first check after the job asks again.
    private bool IsHeldByLabJob(FleetNodeDefinition node) => _cardGuard?.LabJobOn(node.OpenAiEndpoint) is not null;

    private NodeHealthSnapshot InUseByLabJob(FleetNodeDefinition node) =>
        new(node.Name, node.Model, true, true, true, _time.GetUtcNow(), NodeHealthSnapshot.InUseByLabJob);

    // Sends the inference question and records whether the machine answered it, or how it failed.
    private async Task<NodeHealthSnapshot> SendInferenceAsync(
        HttpClient client, FleetNodeDefinition node, HttpRequestMessage request, string? modelId, CancellationToken cancellationToken)
    {
        using HttpResponseMessage inferenceResponse = await SendQuestionAsync(client, node, request, modelId, cancellationToken);
        if (inferenceResponse.StatusCode == HttpStatusCode.Conflict && IsHeldByLabJob(node))
        {
            // The job took the card after the check above, and the guard refused the question.
            return InUseByLabJob(node);
        }

        if (!inferenceResponse.IsSuccessStatusCode)
        {
            string failure = $"inference_http_{(int)inferenceResponse.StatusCode}";
            _inference[node.Name] = (_time.GetUtcNow(), false, failure);
            return new NodeHealthSnapshot(node.Name, node.Model, true, true, false, _time.GetUtcNow(), failure);
        }

        using JsonDocument? completion = await inferenceResponse.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken);
        bool answered = GaveAnswer(completion);
        string? inferenceFailure = answered ? null : "inference_empty";
        DateTimeOffset checkedAt = _time.GetUtcNow();
        _inference[node.Name] = (checkedAt, answered, inferenceFailure);
        return new NodeHealthSnapshot(node.Name, node.Model, true, true, answered, checkedAt, inferenceFailure);
    }

    private static bool ListsModel(OllamaTagsResponse? tags, FleetNodeDefinition node)
    {
        string expectedModel = NormalizeModelTag(node.Model);
        return tags?.Models?.Any(model =>
            string.Equals(NormalizeModelTag(model.Name), expectedModel, StringComparison.Ordinal)) == true;
    }

    // A snapshot that needs no new question: the machine is being measured, or it answered within the inference interval.
    private NodeHealthSnapshot? MeasuredOrRecentSnapshot(FleetNodeDefinition node, bool forceInferenceProbe, DateTimeOffset now)
    {
        if (IsBeingMeasured(node, forceInferenceProbe))
        {
            return SnapshotWhileMeasured(node);
        }

        if (!forceInferenceProbe && _inference.TryGetValue(node.Name, out var recent) &&
            now - recent.AtUtc < InferenceProbeInterval)
        {
            return new NodeHealthSnapshot(node.Name, node.Model, true, true, recent.Answers, now, recent.Failure);
        }

        return null;
    }

    // Whether a completion answered: Ollama's native API ends its answer with "done": true, an OpenAI-compatible server answers with choices.
    private static bool GaveAnswer(JsonDocument? completion)
    {
        JsonElement choices = default;
        bool hasChoice = completion is not null && completion.RootElement.TryGetProperty("choices", out choices) &&
            choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0;
        bool hasFinishReason = hasChoice && choices[0].TryGetProperty("finish_reason", out JsonElement finishReason) &&
            finishReason.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(finishReason.GetString());
        bool hasMessage = hasChoice && choices[0].TryGetProperty("message", out JsonElement message) &&
            (HasText(message, "content") || HasText(message, "reasoning") || HasText(message, "reasoning_content"));
        // Ollama's native API ends its answer with "done": true; an OpenAI-compatible server answers with choices.
        bool nativeAnswer = completion is not null && completion.RootElement.TryGetProperty("done", out JsonElement done) &&
            done.ValueKind == JsonValueKind.True;
        bool answered = nativeAnswer || hasChoice && (hasFinishReason || hasMessage);

        return answered;
    }

    private static bool HasText(JsonElement message, string property) =>
        message.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString());

    private bool IsBeingMeasured(FleetNodeDefinition node, bool forceInferenceProbe) =>
        !forceInferenceProbe && _measuringMachines?.IsMeasuring(node.OllamaRoot) == true;

    private NodeHealthSnapshot SnapshotWhileMeasured(FleetNodeDefinition node) =>
        _snapshots.TryGetValue(node.Name, out NodeHealthSnapshot? snapshot)
            ? snapshot
            : new NodeHealthSnapshot(node.Name, node.Model, true, true, true, _time.GetUtcNow(), "being measured");

    /// <summary>
    /// The question a probe sends, in the form the machine's API takes, and the cases where a probe is skipped altogether.
    /// Ollama's OpenAI-compatible endpoint takes no num_ctx, so a probe through it loads the model at Ollama's own default
    /// window (measured on a worker: 262144 tokens, two thirds of the model out of graphics memory and slow), and the next
    /// real request reloads it at the size the work needs, 10 to 25 seconds each way. Probing every five minutes meant that
    /// reload every five minutes. Through the native API, at the window the model already has, it changes nothing; with
    /// nothing loaded it asks for the smallest window the fleet uses. A server that is not Ollama (api "openai") is probed
    /// through its OpenAI endpoint. A routine probe returns null when a different model is loaded on the machine and this
    /// one is not: loading a second model to ask it a question can push the working one out of graphics memory (measured:
    /// the vision model and the coding model on one worker took turns). A forced probe, which a plan asks for after an
    /// outage, always goes through.
    /// </summary>
    /// <param name="client">The client the machine is asked through.</param>
    /// <param name="node">The machine.</param>
    /// <param name="force">Whether a plan asked for the question.</param>
    /// <param name="cancellationToken">Cancels the question.</param>
    /// <param name="modelId">The id a one-model server lists the node's model under, which its question names the model by; null to use the node's own name.</param>
    internal static async Task<HttpRequestMessage?> InferenceProbeRequestAsync(
        HttpClient client, FleetNodeDefinition node, bool force, CancellationToken cancellationToken, string? modelId = null)
    {
        // A vision machine set to ondemand is asked only for its model list: an image loads the model, and a routine question would keep it loaded.
        if (node.Vision && node.VisionMode == NodeVisionMode.OnDemand && !force)
        {
            return null;
        }

        // Magnitude, Junie Local and Strata run one model at a time and load it on the first request for it: a routine question would load a
        // model of many gigabytes just to ask, and push out whatever was working. Their model list already said they have the model;
        // a real request or a forced probe says whether it answers.
        if (node.HoldsOneModel && !force)
        {
            return null;
        }

        if (node.SpeaksOpenAi)
        {
            return OpenAiProbeRequest(node, modelId);
        }

        (int? loadedWindow, bool thisModelLoaded, bool otherModelLoaded) = await LoadedAsync(client, node, cancellationToken);
        if (loadedWindow is null && otherModelLoaded && !force)
        {
            return null;
        }

        // The hub's model is the largest on the fleet and sits on the owner's own machine: a routine probe does not load it. Measured: a probe
        // every five minutes against Ollama's five-minute keep-alive kept a 22 GB model resident, and the graphics memory full, all day
        // while nobody used it. It is asked when it is loaded anyway, and when a plan asks after an outage.
        if (!thisModelLoaded && node.Fallback && !force)
        {
            return null;
        }

        return NativeProbeRequest(node, loadedWindow ?? ContextLimits.SmallestSize);
    }


    // What Ollama's /api/ps says is loaded: the window this node's model has right now (null when it is not loaded), and
    // whether some other model is loaded. Ollama that cannot say counts as nothing loaded.
    private static async Task<(int? Window, bool ThisModelLoaded, bool OtherModelLoaded)> LoadedAsync(
        HttpClient client, FleetNodeDefinition node, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await client.GetAsync(new Uri(node.OllamaRoot, "api/ps"), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (null, false, false);
            }

            using JsonDocument? loaded = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken);
            if (loaded is null || !loaded.RootElement.TryGetProperty("models", out JsonElement models) || models.ValueKind != JsonValueKind.Array)
            {
                return (null, false, false);
            }

            return LoadedState(models, node);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            return (null, false, false);
        }
    }

    private static (int? Window, bool ThisModelLoaded, bool OtherModelLoaded) LoadedState(JsonElement models, FleetNodeDefinition node)
    {
        string expected = NormalizeModelTag(node.Model);
        int? window = null;
        bool thisLoaded = false;
        bool other = false;
        foreach (JsonElement model in models.EnumerateArray())
        {
            string? name = model.TryGetProperty("name", out JsonElement nameValue) && nameValue.ValueKind == JsonValueKind.String
                ? nameValue.GetString()
                : null;
            if (!string.Equals(NormalizeModelTag(name), expected, StringComparison.Ordinal))
            {
                other |= !string.IsNullOrEmpty(name);
                continue;
            }

            thisLoaded = true;
            if (model.TryGetProperty("context_length", out JsonElement length) && length.ValueKind == JsonValueKind.Number &&
                length.TryGetInt32(out int size) && size > 0)
            {
                window = size;
            }
        }

        return (window, thisLoaded, other);
    }

    // Ollama's /api/tags returns the full "name:tag" form (for example "mymodel:latest") even when a model is referenced
    // without an explicit tag. Both sides are normalized the way Ollama treats a missing tag (as "latest"), so an untagged
    // model is found in the list.
    private static string NormalizeModelTag(string? modelName) =>
        string.IsNullOrEmpty(modelName)
            ? string.Empty
            : modelName.Contains(':') ? modelName : $"{modelName}:latest";
}
