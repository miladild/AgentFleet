using System.Text.Json;

namespace AgentFleet;

/// <summary>Reads Ollama's error replies and turns the common ones into plain sentences.</summary>
internal sealed partial class ModelPullService
{
    private static string? ReadError(string body)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("error", out JsonElement error) ? error.GetString() : null;
        }
        catch (JsonException)
        {
            return string.IsNullOrWhiteSpace(body) ? null : body.Trim();
        }
    }

    /// <summary>A plain sentence for a model download error: a missing model name, a full disk, or otherwise the error as Ollama wrote it.</summary>
    internal static string ExplainError(string error, string model) =>
        error.Contains("file does not exist", StringComparison.OrdinalIgnoreCase) ||
        error.Contains("manifest unknown", StringComparison.OrdinalIgnoreCase)
            ? $"Ollama has no model called {model}. Check the name on https://ollama.com/library."
            : error.Contains("no space left", StringComparison.OrdinalIgnoreCase)
                ? $"That machine ran out of disk space while downloading {model}."
                : error;
}
