using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Reads which models a machine has loaded in memory, so a measurement starts only when the machine is free of
/// other models.
/// </summary>
internal sealed partial class FitProbe
{
    private async Task<LoadedState?> ReadLoadedStateAsync(Uri root, string model, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await ReadPsAsync(root, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            using JsonDocument document = JsonDocument.Parse(body);
            if (!document.RootElement.TryGetProperty("models", out JsonElement models) || models.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string expected = NormalizeTag(model);
            foreach (JsonElement entry in models.EnumerateArray())
            {
                string? name = entry.TryGetProperty("name", out JsonElement nameValue) && nameValue.ValueKind == JsonValueKind.String
                    ? nameValue.GetString()
                    : null;
                if (name is null || !string.Equals(NormalizeTag(name), expected, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return new LoadedState(true, ReadLong(entry, "size") ?? 0, ReadLong(entry, "size_vram") ?? 0);
            }

            return new LoadedState(false, 0, 0);
        }
        catch (Exception exception) when (IsFailure(exception, cancellationToken))
        {
            return null;
        }
    }

    private async Task<HttpResponseMessage> ReadPsAsync(Uri root, CancellationToken cancellationToken) =>
        await client.GetAsync(new Uri(root, "api/ps"), cancellationToken);

    /// <summary>
    /// Whether Ollama holds any model in memory: true or false, or null when the list cannot be read. A caller that must
    /// not disturb a busy machine should treat null as "busy", since it cannot tell.
    /// </summary>
    public async Task<bool?> AnyModelLoadedAsync(Uri root, CancellationToken cancellationToken)
    {
        try
        {
            using HttpResponseMessage response = await ReadPsAsync(root, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return document.RootElement.TryGetProperty("models", out JsonElement models) && models.ValueKind == JsonValueKind.Array
                ? models.GetArrayLength() > 0
                : null;
        }
        catch (Exception exception) when (IsFailure(exception, cancellationToken))
        {
            return null;
        }
    }

    // "name" without a tag means the ":latest" tag, the same way Ollama reads it.
    private static string NormalizeTag(string name)
    {
        string trimmed = name.Trim();
        return trimmed.LastIndexOf(':') > trimmed.LastIndexOf('/') ? trimmed : trimmed + ":latest";
    }

    private static long? ReadLong(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)
            ? number
            : null;

    private sealed record LoadedState(bool Listed, long Size, long SizeVram);
}
