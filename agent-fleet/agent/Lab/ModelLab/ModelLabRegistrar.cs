using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Registers a GGUF file as a model on the hub's Ollama and deletes the models the lab recorded. The hub is the configured fallback node
/// (see FleetOptions) and the computer this backend runs on. When another engine serves the hub, its Ollama is still where the lab
/// keeps its models, at the local address. These calls reach no other machine. A change to the machine
/// and to the lab's records happens under one lock, so a name cannot be taken twice by two requests.
/// </summary>
internal sealed class ModelLabRegistrar : IModelLabRegistrar
{
    /// <summary>The kind of a model used as the file is.</summary>
    public const string BaselineKind = "baseline";

    /// <summary>The kind of a model made by training.</summary>
    public const string TrainedKind = "trained";

    private const string GgufExtension = ".gguf";
    private const string DigestPrefix = "sha256:";

    private readonly FleetOptions _options;
    private readonly ModelLabStore _store;
    private readonly ModelLabOllama _ollama;
    private readonly Uri _localOllama;
    private readonly SemaphoreSlim _changes = new(1, 1);

    /// <summary>Creates the registrar over the saved machine settings, the variant store and the HTTP clients.</summary>
    /// <param name="options">The saved machine settings.</param>
    /// <param name="store">The lab's records of its models.</param>
    /// <param name="clients">The HTTP clients.</param>
    /// <param name="localOllama">The address of this computer's Ollama, for a hub that another engine serves.</param>
    public ModelLabRegistrar(FleetOptions options, ModelLabStore store, IHttpClientFactory clients, Uri localOllama)
    {
        _localOllama = localOllama;
        _options = options;
        _store = store;
        _ollama = new ModelLabOllama(clients);
    }

    // The interface reports only what a training job needs. A model that is already gone is not an error for it.
    /// <inheritdoc />
    async Task<ModelLabTrainedModel> IModelLabRegistrar.RegisterAsync(string kind, string name, string ggufPath, string stockModel, CancellationToken ct)
    {
        ModelLabVariant variant = await RegisterAsync(kind, name, ggufPath, stockModel, ct);
        return new ModelLabTrainedModel(variant.Kind, variant.Name, variant.ToolsSupported);
    }

    /// <inheritdoc />
    async Task IModelLabRegistrar.DeleteAsync(string name, CancellationToken ct)
    {
        try
        {
            await DeleteAsync(name, ct);
        }
        catch (ModelLabException exception) when (exception.Failure == ModelLabFailure.NotFound)
        {
        }
    }

    /// <inheritdoc />
    public Uri OllamaRoot() => OllamaOf(Hub());

    /// <summary>Registers a GGUF file as a model on this computer's Ollama and returns the record kept for it.</summary>
    public async Task<ModelLabVariant> RegisterAsync(string kind, string name, string ggufPath, string stockModel, CancellationToken ct)
    {
        if (kind is not (BaselineKind or TrainedKind))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "kind must be baseline or trained.");
        }

        string variantName = ModelLabService.ValidVariantName(name);
        string baseName = ModelLabService.ValidBaseName(stockModel);
        string filePath = ValidGgufPath(ggufPath);
        FleetNodeDefinition hub = Hub();
        Uri root = OllamaOf(hub);

        await _changes.WaitAsync(ct);
        try
        {
            if (_store.List().Any(variant => variant.Node == hub.Name && ModelLabService.SameName(variant.Name, variantName)))
            {
                throw new ModelLabException(ModelLabFailure.Conflict, $"A model named {variantName} is already recorded on {hub.Name}.");
            }

            IReadOnlyList<string> installed = await _ollama.TagsAsync(root, ct);
            if (installed.Any(model => ModelLabService.SameName(model, variantName)))
            {
                throw new ModelLabException(ModelLabFailure.Conflict, $"{hub.Name} already has a model named {variantName}.");
            }

            // The stock model supplies the chat template. Without it the new model would answer with the wrong prompt format.
            ModelLabShow stock = await _ollama.ShowAsync(root, baseName, ct)
                ?? throw new ModelLabException(ModelLabFailure.NotFound, $"Pull {baseName} first, its chat template is needed.");

            string digest = DigestPrefix + await HashAsync(filePath, ct);
            if (!await _ollama.HasBlobAsync(root, digest, ct))
            {
                await _ollama.UploadBlobAsync(root, digest, filePath, ct);
            }

            Dictionary<string, object> parameters = TypedParameters(stock.Parameters);
            await CreateModelAsync(root, variantName, CreateBody(variantName, Path.GetFileName(filePath), digest, stock, parameters), ct);

            try
            {
                var variant = new ModelLabVariant(
                    Guid.NewGuid().ToString("N"),
                    variantName,
                    hub.Name,
                    baseName,
                    kind,
                    ToElements(parameters),
                    stock.System,
                    DateTimeOffset.UtcNow,
                    await ToolsSupportedAsync(root, variantName, ct));
                _store.Add(variant);
                return variant;
            }
            catch
            {
                // The model is made but not recorded (the record failed, or a stop came first), so it must not stay on the machine without one.
                await RemoveQuietlyAsync(root, variantName);
                throw;
            }
        }
        finally
        {
            _changes.Release();
        }
    }

    /// <summary>Deletes a model the lab recorded, and its record. A name the lab does not have is not found.</summary>
    public async Task DeleteAsync(string name, CancellationToken ct)
    {
        string variantName = ModelLabService.ValidVariantName(name);
        await _changes.WaitAsync(ct);
        try
        {
            ModelLabVariant variant = _store.List().FirstOrDefault(record => ModelLabService.SameName(record.Name, variantName))
                ?? throw new ModelLabException(ModelLabFailure.NotFound, $"The lab has no model named {variantName}.");
            if (!_options.TryGetNode(variant.Node, out FleetNodeDefinition? node) || !(node.Fallback || IsTextOllama(node)))
            {
                throw new ModelLabException(
                    ModelLabFailure.Conflict,
                    $"{variant.Node} is no longer a text machine in the saved settings, so {variantName} cannot be deleted from here.");
            }

            await _ollama.DeleteAsync(OllamaOf(node), variant.Name, ct);
            _store.Remove(variant.Id);
        }
        finally
        {
            _changes.Release();
        }
    }

    private FleetNodeDefinition Hub() =>
        _options.Nodes.SingleOrDefault(node => node.Fallback)
            ?? throw new ModelLabException(ModelLabFailure.NotFound, "The saved settings have no hub, so this computer's Ollama cannot be found.");

    // An Ollama machine has its own address. For a hub that another engine serves it is the local one.
    private Uri OllamaOf(FleetNodeDefinition node) => IsTextOllama(node) ? node.OllamaRoot : _localOllama;

    // Same rule as the text machines the lab lists: an Ollama node that is not a vision machine.
    private static bool IsTextOllama(FleetNodeDefinition node) =>
        !node.Vision && node.IsOllama;

    private static string ValidGgufPath(string? path)
    {
        string value = (path ?? string.Empty).Trim();
        if (value.Length == 0 || value.Contains("://", StringComparison.Ordinal) ||
            !string.Equals(Path.GetExtension(value), GgufExtension, StringComparison.OrdinalIgnoreCase) || !File.Exists(value))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "ggufPath must be the path of an existing .gguf file on this computer.");
        }

        return Path.GetFullPath(value);
    }

    // The file is read in large sequential chunks through one pooled buffer; small reads over a slow share would wait on each one.
    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, ModelLabOllama.FileBufferBytes, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(ModelLabOllama.FileBufferBytes);
        try
        {
            int read;
            while ((read = await file.ReadAsync(buffer.AsMemory(0, ModelLabOllama.FileBufferBytes), ct)) > 0)
            {
                hash.AppendData(buffer, 0, read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    // A create cancelled by a stop may already have reached Ollama, so the model it names is removed when the create is cancelled.
    private async Task CreateModelAsync(Uri root, string name, IReadOnlyDictionary<string, object?> body, CancellationToken ct)
    {
        try
        {
            await _ollama.CreateFromFilesAsync(root, body, ct);
        }
        catch (OperationCanceledException)
        {
            await RemoveQuietlyAsync(root, name);
            throw;
        }
    }

    // The request sends only the fields the stock model's show answer has. A renderer or parser model has both, and they are
    // needed so Ollama formats the prompt and reads the reply the way the stock model does.
    private static Dictionary<string, object?> CreateBody(string name, string fileName, string digest, ModelLabShow stock, IReadOnlyDictionary<string, object> parameters)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = name,
            ["files"] = new Dictionary<string, string> { [fileName] = digest },
            ["stream"] = false,
        };
        if (!string.IsNullOrEmpty(stock.Template))
        {
            body["template"] = stock.Template;
        }

        if (!string.IsNullOrEmpty(stock.Renderer))
        {
            body["renderer"] = stock.Renderer;
        }

        if (!string.IsNullOrEmpty(stock.Parser))
        {
            body["parser"] = stock.Parser;
        }

        if (!string.IsNullOrEmpty(stock.System))
        {
            body["system"] = stock.System;
        }

        if (parameters.Count > 0)
        {
            body["parameters"] = parameters;
        }

        return body;
    }

    /// <summary>
    /// Turns the stock model's parameter text into typed values: whole numbers and decimals become numbers, true and false become
    /// booleans, a stop sequence is always a list, and anything else stays text.
    /// </summary>
    internal static Dictionary<string, object> TypedParameters(IReadOnlyDictionary<string, object> text)
    {
        Dictionary<string, object> typed = new(StringComparer.Ordinal);
        foreach ((string key, object value) in text)
        {
            typed[key] = value switch
            {
                string[] list => list,
                string single when key == "stop" => new[] { single },
                string single => Typed(single),
                _ => value,
            };
        }

        return typed;
    }

    private static object Typed(string text)
    {
        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long whole))
        {
            return whole;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
        {
            return number;
        }

        return text is "true" or "false" ? text == "true" : text;
    }

    private static Dictionary<string, JsonElement> ToElements(Dictionary<string, object> parameters)
    {
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        return document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal);
    }

    private async Task<bool> ToolsSupportedAsync(Uri root, string name, CancellationToken ct)
    {
        try
        {
            ModelLabShow? show = await _ollama.ShowAsync(root, name, ct);
            return show?.Capabilities.Contains("tools", StringComparer.Ordinal) ?? false;
        }
        catch (ModelLabException)
        {
            // The model exists and is recorded; a capabilities read that fails leaves the flag off rather than failing the register.
            return false;
        }
    }

    private async Task RemoveQuietlyAsync(Uri root, string name)
    {
        try
        {
            await _ollama.DeleteAsync(root, name, CancellationToken.None);
        }
        catch (ModelLabException)
        {
            // The original failure is the one the caller needs to see; a failed clean-up is left to the owner to remove.
        }
    }
}
