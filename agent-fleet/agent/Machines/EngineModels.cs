using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentFleet;

/// <summary>
/// A Magnitude server's model list (GET /inference/v1/models). Each entry has Magnitude's own id ("local:...") and, for a model it
/// found in another app's folder, the name that app gives it (an Ollama tag such as "qwen4:35b-a3b-q4_K_M"). A request may name a
/// model either way, so a node's model setting matches an entry by either. The list gives no file sizes.
/// </summary>
internal static class EngineModels
{
    /// <summary>One model the server can run.</summary>
    /// <param name="Id">Magnitude's id for the model.</param>
    /// <param name="Name">The name another app gives it (or the id when it has none).</param>
    /// <param name="ContextLength">The context the server serves it with, when it says.</param>
    internal sealed record Entry(string Id, string Name, int? ContextLength);

    /// <summary>The entries of a model list reply; empty when it has none.</summary>
    public static IReadOnlyList<Entry> Parse(ModelsReply? reply) =>
        [.. (reply?.Data ?? [])
            .Where(model => !string.IsNullOrWhiteSpace(model.Id))
            .Select(model => new Entry(model.Id!, string.IsNullOrWhiteSpace(model.Name) ? model.Id! : model.Name!, model.ContextLength))];

    /// <summary>Reads the list from the server. Throws what the HTTP call or the JSON reader throws.</summary>
    public static async Task<IReadOnlyList<Entry>> ReadAsync(HttpClient client, Uri modelsEndpoint, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(modelsEndpoint, cancellationToken);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadFromJsonAsync<ModelsReply>(cancellationToken));
    }

    /// <summary>True when the entry is the model a node names, by Magnitude's id or by the other app's name.</summary>
    public static bool Matches(Entry entry, string model)
    {
        string wanted = Tag(model);
        return string.Equals(Tag(entry.Id), wanted, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(Tag(entry.Name), wanted, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The id a request to the server names the model by: the id of the entry the node's model setting matches, or the setting itself
    /// when no entry does (the server then says what is wrong with the name). Magnitude loads a model that is not loaded yet only by
    /// its own id, and Junie Local takes only the exact spelling of its own.
    /// </summary>
    /// <param name="model">The model the node names.</param>
    /// <param name="entries">The server's model list.</param>
    public static string IdFor(string model, IReadOnlyList<Entry> entries) =>
        entries.FirstOrDefault(entry => Matches(entry, model))?.Id ?? model;

    // Ollama treats "name" and "name:latest" as the same model.
    private static string Tag(string name)
    {
        string trimmed = name.Trim();
        return trimmed.Contains(':', StringComparison.Ordinal) ? trimmed : trimmed + ":latest";
    }

    /// <summary>The model list reply.</summary>
    internal sealed record ModelsReply([property: JsonPropertyName("data")] IReadOnlyList<ModelsReplyEntry>? Data);

    /// <summary>One entry of the reply, with the fields the fleet reads.</summary>
    internal sealed record ModelsReplyEntry(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("context_length")] int? ContextLength);

    /// <summary>True for the exceptions a model list read can end in that mean "could not be read", not a bug.</summary>
    public static bool IsReadFailure(Exception exception) =>
        exception is HttpRequestException or JsonException or NotSupportedException;
}
