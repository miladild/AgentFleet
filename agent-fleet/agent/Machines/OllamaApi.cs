using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The two plain reads of an Ollama server's native API, the version and the model names. Each caller passes
/// the client and the time it allows, because the checks wait for different lengths of time.
/// </summary>
internal static class OllamaApi
{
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
