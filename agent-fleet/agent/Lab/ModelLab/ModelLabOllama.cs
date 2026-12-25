using System.Net;
using System.Text.Json;

namespace AgentFleet;

/// <summary>What an Ollama machine says about one model: its system prompt, parameters and capabilities.</summary>
internal sealed record ModelLabShow(
    string? System,
    IReadOnlyDictionary<string, object> Parameters,
    IReadOnlyList<string> Capabilities,
    string? Template = null,
    string? Renderer = null,
    string? Parser = null);

/// <summary>
/// The calls the model lab makes to an Ollama machine's native API. The caller passes the machine's root address, which comes
/// from the saved settings only. Every failure is a <see cref="ModelLabException"/> whose message is what Ollama said.
/// </summary>
internal sealed class ModelLabOllama(IHttpClientFactory clients)
{
    /// <summary>The name of the HTTP client for these calls. It never follows a redirect, so a request cannot move to another host.</summary>
    public const string HttpClientName = "model-lab";

    /// <summary>The size of each read and each upload write when a model file is hashed or sent: 1 MB, so a large file moves in few calls.</summary>
    internal const int FileBufferBytes = 1024 * 1024;

    private const string ShowPath = "api/show";
    private const string CreatePath = "api/create";
    private const string DeletePath = "api/delete";
    private const string PsPath = "api/ps";
    private const string GeneratePath = "api/generate";

    private static readonly TimeSpan QuickLimit = TimeSpan.FromSeconds(30);

    // Loading a large model into memory can take minutes on a slow disk.
    private static readonly TimeSpan LoadLimit = TimeSpan.FromMinutes(10);

    // Creating a variant reads and rewrites the model's weights, which can take minutes on a slow disk.
    private static readonly TimeSpan CreateLimit = TimeSpan.FromMinutes(10);

    // A model file is several gigabytes; over a slow link its upload alone can take hours.
    private static readonly TimeSpan UploadLimit = TimeSpan.FromHours(4);

    /// <summary>The address of this computer's own Ollama: the setting for it, or Ollama's usual local address.</summary>
    public static Uri LocalRoot(IConfiguration configuration) => new(configuration["FLEET_MODELLAB_OLLAMA"] ?? "http://127.0.0.1:11434/");

    /// <summary>The names of the models a machine has, as Ollama lists them (name:tag).</summary>
    public async Task<IReadOnlyList<string>> TagsAsync(Uri root, CancellationToken ct)
    {
        const string action = "list its models";
        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Get, root, OllamaAddress.TagsPath, null, QuickLimit, action, ct);
        Require(status, text, action);
        using JsonDocument document = Parse(text, action);
        return ModelNames(document.RootElement);
    }

    private static List<string> ModelNames(JsonElement root)
    {
        List<string> names = [];
        if (root.TryGetProperty("models", out JsonElement models) && models.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement model in models.EnumerateArray())
            {
                if (model.TryGetProperty("name", out JsonElement name) && name.ValueKind == JsonValueKind.String && name.GetString() is { } value)
                {
                    names.Add(value);
                }
            }
        }

        return names;
    }

    /// <summary>The names of the models a machine has loaded in memory, from api/ps.</summary>
    public async Task<IReadOnlyList<string>> LoadedAsync(Uri root, CancellationToken ct)
    {
        const string action = "list its loaded models";
        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Get, root, PsPath, null, QuickLimit, action, ct);
        Require(status, text, action);
        using JsonDocument document = Parse(text, action);
        return ModelNames(document.RootElement);
    }

    /// <summary>
    /// Unloads every model a machine has loaded, so a job can use the whole GPU. A failed list is an error: the caller cannot
    /// tell what is still loaded.
    /// </summary>
    public async Task UnloadLoadedAsync(Uri root, CancellationToken ct)
    {
        IReadOnlyList<string> loaded = await LoadedAsync(root, ct);
        foreach (string model in loaded)
        {
            await UnloadAsync(root, model, ct);
        }
    }

    /// <summary>Unloads a model from memory by asking Ollama to keep it for zero seconds. The model stays installed.</summary>
    public async Task UnloadAsync(Uri root, string model, CancellationToken ct)
    {
        const string action = "unload the model";
        var body = new Dictionary<string, object?> { ["model"] = model, ["keep_alive"] = 0 };
        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Post, root, GeneratePath, body, QuickLimit, action, ct);
        Require(status, text, action);
    }

    /// <summary>Sends one short request so the model is loaded and ready. The reply is not used; the load time is what the caller measures.</summary>
    public async Task WarmAsync(Uri root, string model, CancellationToken ct)
    {
        const string action = "warm up the model";
        var body = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["prompt"] = "Reply with OK.",
            ["stream"] = false,
            ["options"] = new Dictionary<string, object?> { ["num_predict"] = 1 },
        };
        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Post, root, GeneratePath, body, LoadLimit, action, ct);
        Require(status, text, action);
    }

    /// <summary>What the machine says about one model. Null when the machine has no model of that name.</summary>
    public async Task<ModelLabShow?> ShowAsync(Uri root, string model, CancellationToken ct)
    {
        const string action = "show the model";
        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Post, root, ShowPath, new Dictionary<string, object?> { ["model"] = model }, QuickLimit, action, ct);
        if (status == HttpStatusCode.NotFound)
        {
            return null;
        }

        Require(status, text, action);
        using JsonDocument document = Parse(text, action);
        JsonElement top = document.RootElement;
        List<string> capabilities = [];
        if (top.TryGetProperty("capabilities", out JsonElement list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement capability in list.EnumerateArray())
            {
                if (capability.ValueKind == JsonValueKind.String && capability.GetString() is { } value)
                {
                    capabilities.Add(value);
                }
            }
        }

        return new ModelLabShow(
            StringProperty(top, "system"),
            ParseParameterText(StringProperty(top, "parameters")),
            capabilities,
            StringProperty(top, "template"),
            StringProperty(top, "renderer"),
            StringProperty(top, "parser"));
    }

    /// <summary>Whether the machine already holds the blob with this digest ("sha256:&lt;hex&gt;"). HEAD answers 200 or 404.</summary>
    public async Task<bool> HasBlobAsync(Uri root, string digest, CancellationToken ct)
    {
        const string action = "check for the model file";
        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Head, root, BlobPath(digest), null, QuickLimit, action, ct);
        if (status == HttpStatusCode.NotFound)
        {
            return false;
        }

        Require(status, text, action);
        return true;
    }

    /// <summary>Uploads a local file as the blob with this digest. The file is streamed, not read into memory.</summary>
    public async Task UploadBlobAsync(Uri root, string digest, string path, CancellationToken ct)
    {
        const string action = "receive the model file";
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var content = new StreamContent(file, FileBufferBytes);
        content.Headers.ContentLength = file.Length;
        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Post, root, BlobPath(digest), content, UploadLimit, action, ct);
        Require(status, text, action);
    }

    /// <summary>Makes a model from blobs already on the machine. The body is sent as given; the caller decides its fields. Not streamed.</summary>
    public async Task CreateFromFilesAsync(Uri root, IReadOnlyDictionary<string, object?> body, CancellationToken ct)
    {
        const string action = "create the model";
        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Post, root, CreatePath, body, CreateLimit, action, ct);
        Require(status, text, action);
    }

    /// <summary>Makes a model named <paramref name="name"/> from an installed model, with the given parameters and system prompt. Not streamed.</summary>
    public async Task CreateAsync(Uri root, string name, string from, IReadOnlyDictionary<string, JsonElement> parameters, string? system, CancellationToken ct)
    {
        const string action = "create the variant";
        var body = new Dictionary<string, object?>
        {
            ["model"] = name,
            ["from"] = from,
            ["parameters"] = parameters,
            ["stream"] = false,
        };
        if (system is not null)
        {
            body["system"] = system;
        }

        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Post, root, CreatePath, body, CreateLimit, action, ct);
        Require(status, text, action);
    }

    /// <summary>Deletes a model. Returns false when the machine did not have it.</summary>
    public async Task<bool> DeleteAsync(Uri root, string name, CancellationToken ct)
    {
        const string action = "delete the model";
        (HttpStatusCode status, string text) = await SendAsync(HttpMethod.Delete, root, DeletePath, new Dictionary<string, object?> { ["model"] = name }, QuickLimit, action, ct);
        if (status == HttpStatusCode.NotFound)
        {
            return false;
        }

        Require(status, text, action);
        return true;
    }

    /// <summary>
    /// Reads Ollama's parameter text, one "name value" per line, into a map. A name given more than once (stop) gives a list
    /// of its values; a single value is a string. Quotes around a value are removed.
    /// </summary>
    public static Dictionary<string, object> ParseParameterText(string? text)
    {
        Dictionary<string, List<string>> values = new(StringComparer.Ordinal);
        foreach (string raw in (text ?? string.Empty).Split('\n'))
        {
            string line = raw.Trim();
            int space = line.IndexOfAny([' ', '\t']);
            if (space <= 0)
            {
                continue;
            }

            string key = line[..space];
            string value = line[(space + 1)..].Trim();
            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1];
            }

            if (!values.TryGetValue(key, out List<string>? list))
            {
                list = [];
                values[key] = list;
            }

            list.Add(value);
        }

        Dictionary<string, object> result = new(StringComparer.Ordinal);
        foreach ((string key, List<string> list) in values)
        {
            result[key] = list.Count == 1 ? list[0] : list.ToArray();
        }

        return result;
    }

    private static string BlobPath(string digest) => "api/blobs/" + digest;

    // A body that is already HTTP content (a streamed file) is sent as it is; anything else is sent as JSON.
    private async Task<(HttpStatusCode Status, string Text)> SendAsync(HttpMethod method, Uri root, string path, object? body, TimeSpan limit, string action, CancellationToken ct)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit);
        using HttpClient client = clients.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(method, OllamaAddress.Endpoint(root, path));
        if (body is HttpContent content)
        {
            request.Content = content;
        }
        else if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, timeout.Token);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(timeout.Token));
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            throw new ModelLabException(ModelLabFailure.Upstream, $"Ollama could not {action}: {exception.Message}", exception);
        }
    }

    private static void Require(HttpStatusCode status, string text, string action)
    {
        string? error = ErrorText(text);
        if ((int)status is >= 200 and < 300 && error is null)
        {
            return;
        }

        throw new ModelLabException(ModelLabFailure.Upstream, $"Ollama could not {action}: {error ?? $"it answered with status {(int)status}"}");
    }

    private static string? ErrorText(string text)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object && StringProperty(document.RootElement, "error") is { } error
                ? error
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonDocument Parse(string text, string action)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new ModelLabException(ModelLabFailure.Upstream, $"Ollama could not {action}: its answer was not JSON.");
        }
    }

    private static string? StringProperty(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
