using System.Net.Http.Json;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Puts one question to one Ollama model. Every call has the same options: a fixed seed, no randomness and the same limits, so two
/// models can be compared by their answers. It uses the lab's HTTP client, so the graphics-card guard sees the request.
/// </summary>
internal sealed class ModelLabChat(IHttpClientFactory clients)
{
    /// <summary>The longest answer, in tokens.</summary>
    public const int MaxAnswerTokens = 1024;

    // Room for the longest question in any language and the longest answer.
    private const int ContextTokens = 8192;
    private const int Seed = 42;
    private const string ChatPath = "api/chat";

    /// <summary>The answer of the model to the question. Failures are a <see cref="ModelLabException"/> with what Ollama said.</summary>
    public async Task<string> AnswerAsync(Uri root, string model, string question, CancellationToken ct)
    {
        var body = new
        {
            model,
            messages = new[] { new { role = "user", content = question } },
            stream = false,
            // Thinking would use up the answer's length limit before the answer starts.
            think = false,
            // The model leaves the memory as soon as it has answered or the request is given up, also when a later unload fails.
            keep_alive = 0,
            options = new { seed = Seed, temperature = 0, num_predict = MaxAnswerTokens, num_ctx = ContextTokens },
        };
        using HttpClient client = clients.CreateClient(ModelLabOllama.HttpClientName);
        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(OllamaAddress.Endpoint(root, ChatPath), body, ct);
            string text = await response.Content.ReadAsStringAsync(ct);
            return Read(text, "message", "content") is { } answer && response.IsSuccessStatusCode
                ? answer.Trim()
                : throw Failure(model, Read(text, "error") ?? $"it answered with status {(int)response.StatusCode}");
        }
        catch (HttpRequestException exception)
        {
            throw Failure(model, exception.Message);
        }
    }

    private static ModelLabException Failure(string model, string reason) =>
        new(ModelLabFailure.Upstream, $"Ollama could not get an answer from {model}: {reason}");

    // The text at a path of property names, or null when the reply does not have it.
    private static string? Read(string json, params string[] path)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement element = document.RootElement;
            foreach (string name in path)
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
                {
                    return null;
                }
            }

            return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
