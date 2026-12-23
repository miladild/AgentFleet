using System.Text.Json;

namespace AgentFleet;

/// <summary>What a one-model engine is doing with its model, as far as its status says.</summary>
internal enum EngineActivity
{
    /// <summary>The status was read but does not say whether the model is loaded.</summary>
    Unknown,

    /// <summary>No model is loaded. The next request loads it, which takes tens of seconds.</summary>
    Unloaded,

    /// <summary>The model is being loaded.</summary>
    Loading,

    /// <summary>The model is loaded and nothing is running or waiting.</summary>
    Idle,

    /// <summary>The model is loaded and a request is running or waiting.</summary>
    Busy
}

/// <summary>
/// What a Junie Local or Strata server says about its model at one moment. Only booleans, numbers and the fixed phase words of its status are
/// used: nothing the server writes as free text (a detail line, an error, a name or a path) is read into it, kept or logged.
/// </summary>
/// <param name="Activity">Whether the model is unloaded, loading, loaded and idle, or loaded and busy.</param>
/// <param name="Running">How many requests the model is working on, or null when the status does not say.</param>
/// <param name="Waiting">How many requests wait behind those, or null when the status does not say.</param>
/// <param name="GpuFreeMiB">The free graphics memory in MiB while the model is loaded; null when it is not (the server's figure is then a stale sample) or the status does not say.</param>
/// <param name="GpuTotalMiB">The graphics memory in MiB while the model is loaded; null when it is not or the status does not say.</param>
/// <param name="ContextLimit">The context size the model is served with, in tokens, or null when the status does not say.</param>
/// <param name="ReadAtUtc">When the status was read.</param>
internal sealed record EngineState(
    EngineActivity Activity,
    int? Running,
    int? Waiting,
    int? GpuFreeMiB,
    int? GpuTotalMiB,
    int? ContextLimit,
    DateTimeOffset ReadAtUtc);

/// <summary>
/// Reads the status of a Junie Local or Strata server, which it serves next to its model list. The server answers it in a few milliseconds, also
/// while it loads its model or generates, so the fleet can tell whether the model is loaded, loading or busy without asking a
/// question. Every request goes out through <see cref="NodeApi.WithKey"/>, as every other request to that server does.
/// </summary>
internal static class EngineStatus
{
    // A phase of the server's status that says its model is being loaded starts with this word ("loading_model").
    private const string LoadingPhase = "load";

    /// <summary>The address of a machine's status: its API address and /status.</summary>
    /// <param name="node">The machine.</param>
    public static Uri AddressOf(FleetNodeDefinition node) => new(node.OpenAiEndpoint.ToString().TrimEnd('/') + "/status");

    /// <summary>The state a status document of this kind of server describes; null when it is not a JSON object.</summary>
    /// <param name="root">The status document.</param>
    /// <param name="api">The machine's api setting.</param>
    /// <param name="now">The time to record as the moment of the read.</param>
    public static EngineState? Parse(JsonElement root, string? api, DateTimeOffset now) =>
        NodeApi.IsStrata(api) ? ParseStrata(root, now) : ParseJunie(root, now);

    /// <summary>
    /// The state a Strata status describes: "loaded", the requests running and waiting together ("activity.in_flight"), how many it answers
    /// at once ("concurrency.serving"), the graphics card ("machine.gpu") and the context size. A field that is missing is left out. A model
    /// that is not loaded while a request is in flight is being loaded for it.
    /// </summary>
    /// <param name="root">The status document.</param>
    /// <param name="now">The time to record as the moment of the read.</param>
    private static EngineState? ParseStrata(JsonElement root, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        int? inFlight = Count(Member(root, "activity"), "in_flight");
        int serving = Math.Max(1, Count(Member(root, "concurrency"), "serving") ?? 1);
        EngineActivity activity = Member(root, "loaded").ValueKind switch
        {
            JsonValueKind.True => inFlight > 0 ? EngineActivity.Busy : EngineActivity.Idle,
            JsonValueKind.False => inFlight > 0 ? EngineActivity.Loading : EngineActivity.Unloaded,
            _ => EngineActivity.Unknown
        };

        JsonElement gpu = Member(Member(root, "machine"), "gpu");
        int? total = activity is EngineActivity.Idle or EngineActivity.Busy ? Count(gpu, "total_mib") : null;
        return new EngineState(
            activity,
            inFlight is { } running ? Math.Min(running, serving) : null,
            inFlight is { } all ? Math.Max(0, all - serving) : null,
            total is { } size && Count(gpu, "used_mib") is { } used ? Math.Max(0, size - used) : null,
            total,
            Count(root, "cache_max_tokens"),
            now);
    }

    /// <summary>
    /// The state a Junie Local status describes. Null when the document is not a JSON object; a status without a readable
    /// model.loaded gives <see cref="EngineActivity.Unknown"/>. A number that is negative or not a number is left out.
    /// </summary>
    /// <param name="root">The status document.</param>
    /// <param name="now">The time to record as the moment of the read.</param>
    private static EngineState? ParseJunie(JsonElement root, DateTimeOffset now)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        JsonElement model = Member(root, "model");
        JsonElement inference = Member(root, "inference");
        JsonElement gpu = Member(Member(root, "memory"), "gpu");
        int? inFlight = Count(inference, "in_flight");
        int? waiting = Count(inference, "queue_depth");
        bool inProgress = Member(inference, "in_progress").ValueKind == JsonValueKind.True;

        // In flight counts the request that runs and the ones that wait behind it; a status that only says a request is in progress has one running.
        int? running = inFlight is { } counted ? Math.Max(inProgress ? 1 : 0, counted - (waiting ?? 0)) : inProgress ? 1 : null;
        bool working = inProgress || inFlight > 0 || waiting > 0;
        EngineActivity activity = ActivityOf(root, Member(model, "loaded").ValueKind, working);

        // The graphics memory figures are a sample from when the model was last loaded and are still there, stale, after it has been
        // unloaded: they are given only while the model is loaded, so that nothing shows them as live.
        bool loaded = activity is EngineActivity.Idle or EngineActivity.Busy;
        return new EngineState(
            activity,
            running,
            waiting,
            loaded ? Count(gpu, "freeMiB") : null,
            loaded ? Count(gpu, "totalMiB") : null,
            Count(model, "context_limit"),
            now);
    }

    /// <summary>
    /// Asks the machine for its status. Null when it cannot be read: the server answers with an error or has no status (an older
    /// version), the answer is not JSON, or the request fails or times out. Throws only when the caller cancels.
    /// </summary>
    /// <param name="client">The client the machine is asked through.</param>
    /// <param name="node">The machine.</param>
    /// <param name="now">The time to record as the moment of the read.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    public static async Task<EngineState?> ReadAsync(HttpClient client, FleetNodeDefinition node, DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            using HttpRequestMessage request = NodeApi.WithKey(new HttpRequestMessage(HttpMethod.Get, AddressOf(node)), node.Api);
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument? status = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken);
            return status is null ? null : Parse(status.RootElement, node.Api, now);
        }
        catch (Exception exception) when (EngineModels.IsReadFailure(exception) || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    // Loaded, with or without work; not loaded and on its way to loaded, or not; or not said at all.
    private static EngineActivity ActivityOf(JsonElement root, JsonValueKind loaded, bool working)
    {
        if (loaded == JsonValueKind.True)
        {
            return working ? EngineActivity.Busy : EngineActivity.Idle;
        }

        if (loaded != JsonValueKind.False)
        {
            return EngineActivity.Unknown;
        }

        JsonElement windows = Member(Member(root, "extra"), "windows");
        return StartsLoading(root, "phase") || StartsLoading(windows, "status") || StartsLoading(windows, "phase")
            ? EngineActivity.Loading
            : EngineActivity.Unloaded;
    }

    // Whether a phase word says the model is loading. The word is compared and dropped; it is not kept.
    private static bool StartsLoading(JsonElement parent, string name) =>
        Member(parent, name) is { ValueKind: JsonValueKind.String } phase && phase.GetString()?.StartsWith(LoadingPhase, StringComparison.OrdinalIgnoreCase) == true;

    // The named member of an object, or an element of no kind (which has no members) when there is none.
    private static JsonElement Member(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement value) ? value : default;

    // A whole number that is not negative, or null for anything else.
    private static int? Count(JsonElement parent, string name)
    {
        JsonElement value = Member(parent, name);
        if (value.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        if (value.TryGetInt32(out int whole))
        {
            return whole >= 0 ? whole : null;
        }

        return value.TryGetDouble(out double number) && number is >= 0 and <= int.MaxValue ? (int)Math.Round(number) : null;
    }
}
