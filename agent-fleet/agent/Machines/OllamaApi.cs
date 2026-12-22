using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The plain reads of an Ollama server's native API: the version, the model names and the models it has loaded. Each caller passes
/// the client and the time it allows, because the checks wait for different lengths of time.
/// </summary>
internal static class OllamaApi
{
    /// <summary>One model an Ollama server has loaded: its name, and the graphics memory it holds in bytes (0 when it runs on the processor alone).</summary>
    internal sealed record LoadedModel(string Name, long Vram)
    {
        /// <summary>The graphics memory held, in mebibytes.</summary>
        public long VramMiB => Vram / (1024 * 1024);
    }

    /// <summary>
    /// The models in an answer of the loaded-models call. Any model without a name or a memory figure is left out; a document that is
    /// not JSON throws JsonException.
    /// </summary>
    /// <param name="json">The answer's text.</param>
    internal static IReadOnlyList<LoadedModel> ParseLoaded(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        var loaded = new List<LoadedModel>();
        if (document.RootElement.ValueKind == JsonValueKind.Object &&
            document.RootElement.TryGetProperty("models", out JsonElement models) && models.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement model in models.EnumerateArray())
            {
                if (model.ValueKind == JsonValueKind.Object &&
                    model.TryGetProperty("name", out JsonElement name) && name.ValueKind == JsonValueKind.String &&
                    model.TryGetProperty("size_vram", out JsonElement vram) && vram.ValueKind == JsonValueKind.Number && vram.TryGetInt64(out long bytes))
                {
                    loaded.Add(new LoadedModel(name.GetString()!, bytes));
                }
            }
        }

        return loaded;
    }

    /// <summary>
    /// Lists the models a server has loaded and the graphics memory each holds. Null when it does not answer or its answer cannot be
    /// read; a cancelled read also comes back as null, as with the model list.
    /// </summary>
    internal static async Task<IReadOnlyList<LoadedModel>?> LoadedAsync(HttpClient client, Uri root, TimeSpan timeout, CancellationToken ct)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using HttpResponseMessage response = await client.GetAsync(OllamaAddress.Endpoint(root, OllamaAddress.LoadedPath), limit.Token);
            return response.IsSuccessStatusCode ? ParseLoaded(await response.Content.ReadAsStringAsync(limit.Token)) : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Asks a server which version it runs. Null when it does not answer or gives no version. A cancelled
    /// caller gets the cancellation back, not null, so an update does not mistake it for a server that is down.
    /// </summary>
    internal static async Task<string?> VersionAsync(HttpClient client, Uri root, TimeSpan timeout, CancellationToken ct)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using HttpResponseMessage response = await client.GetAsync(OllamaAddress.Endpoint(root, OllamaAddress.VersionPath), HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string body = await OllamaUpdateService.ReadLimitedAsync(response.Content, 64 * 1024, limit.Token);
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("version", out JsonElement version) && version.ValueKind == JsonValueKind.String
                ? version.GetString()
                : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return null;
        }
    }

    /// <summary>
    /// Lists the names of the models a server has. Null when it does not answer. The setup checks read a missing
    /// answer as "not reachable" and carry on, so a cancelled read also comes back as null here.
    /// </summary>
    internal static async Task<IReadOnlyList<string>?> TagsAsync(HttpClient client, Uri root, TimeSpan timeout, CancellationToken ct)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using HttpResponseMessage response = await client.GetAsync(OllamaAddress.Endpoint(root, OllamaAddress.TagsPath), limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
            return document.RootElement.TryGetProperty("models", out JsonElement models) && models.ValueKind == JsonValueKind.Array
                ? models.EnumerateArray().Select(model => model.TryGetProperty("name", out JsonElement name) ? name.GetString() : null)
                    .OfType<string>().ToList()
                : [];
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }
}
