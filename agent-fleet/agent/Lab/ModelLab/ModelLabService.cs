using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>
/// The model lab: lists the text machines that use Ollama and their models, shows an installed model's settings, and creates
/// and deletes settings variants. Machines are chosen only by their configured name, so no caller can name an address.
/// </summary>
internal sealed class ModelLabService
{
    private const string SettingsKind = "settings";
    private const string VariantPrefix = "lab-";
    private const string DefaultTag = ":latest";

    private static readonly Regex BaseModelName = new(@"^[a-z0-9][a-z0-9._:/-]{0,95}\z", RegexOptions.CultureInvariant);
    private static readonly Regex VariantName = new(@"^lab-[a-z0-9][a-z0-9._-]{0,59}(:[a-z0-9._-]{1,30})?\z", RegexOptions.CultureInvariant);

    private readonly FleetOptions _options;
    private readonly ModelLabStore _store;
    private readonly ModelLabOllama _ollama;

    // Creating and deleting change Ollama and the store together. The name check and the create must not interleave with another change.
    private readonly SemaphoreSlim _changes = new(1, 1);

    /// <summary>Creates the service over the saved machine settings, the variant store and the HTTP clients.</summary>
    public ModelLabService(FleetOptions options, ModelLabStore store, IHttpClientFactory clients)
    {
        _options = options;
        _store = store;
        _ollama = new ModelLabOllama(clients);
    }

    /// <summary>The text machines that use the Ollama API, with the model each is configured to serve.</summary>
    public IReadOnlyList<ModelLabMachine> Machines() =>
        [.. _options.Nodes.Where(IsTextOllama).Select(node => new ModelLabMachine(node.Name, node.Model))];

    /// <summary>The models a machine has, as Ollama names them.</summary>
    public Task<IReadOnlyList<string>> ModelsAsync(string? node, CancellationToken ct) =>
        _ollama.TagsAsync(TextNode(node).OllamaRoot, ct);

    /// <summary>
    /// Unloads every model the machine has loaded, then loads the given model with one short request, so a timed run starts
    /// with it ready. Models stay installed; only memory is freed.
    /// </summary>
    public async Task WarmUpAsync(string? node, string model, CancellationToken ct)
    {
        Uri root = TextNode(node).OllamaRoot;
        foreach (string loaded in await _ollama.LoadedAsync(root, ct))
        {
            await _ollama.UnloadAsync(root, loaded, ct);
        }

        await _ollama.WarmAsync(root, model, ct);
    }

    /// <summary>An installed model's system prompt, parameters and capabilities, with the settings table.</summary>
    public async Task<ModelLabBase> BaseAsync(string? node, string? model, CancellationToken ct)
    {
        FleetNodeDefinition machine = TextNode(node);
        string name = ValidBaseName(model);
        ModelLabShow show = await _ollama.ShowAsync(machine.OllamaRoot, name, ct)
            ?? throw new ModelLabException(ModelLabFailure.NotFound, $"{machine.Name} has no model named {name}.");
        return new ModelLabBase(
            machine.Name,
            name,
            show.System,
            show.Parameters,
            show.Capabilities,
            [.. ModelLabSettings.All.Select(setting => new ModelLabSettingView(setting.Name, setting.Kind, setting.AffectsPlanRuns, setting.Note))]);
    }

    /// <summary>The variants the lab has created, oldest first.</summary>
    public IReadOnlyList<ModelLabVariant> Variants() => _store.List();

    /// <summary>
    /// Creates a variant of an installed model on a text machine. The name gets the lab- prefix when it lacks it, and must not
    /// already exist on the machine or in the lab's records for that machine.
    /// </summary>
    public async Task<ModelLabVariant> CreateAsync(ModelLabVariantRequest request, CancellationToken ct)
    {
        string baseName = ValidBaseName(request.BaseModel);
        string variantName = ValidVariantName(request.Name);
        Dictionary<string, JsonElement> parameters = request.Parameters ?? [];
        if (!ModelLabSettings.TryValidateParameters(parameters, out string? problem))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, problem ?? "The parameters are not valid.");
        }

        string? system = string.IsNullOrWhiteSpace(request.System) ? null : request.System;
        if (system is { Length: > ModelLabSettings.MaxSystemLength })
        {
            throw new ModelLabException(ModelLabFailure.Invalid, $"system must be at most {ModelLabSettings.MaxSystemLength} characters.");
        }

        FleetNodeDefinition machine = TextNode(request.Node);
        await _changes.WaitAsync(ct);
        try
        {
            if (_store.List().Any(variant => variant.Node == machine.Name && SameName(variant.Name, variantName)))
            {
                throw new ModelLabException(ModelLabFailure.Conflict, $"A variant named {variantName} already exists on {machine.Name}.");
            }

            Uri root = machine.OllamaRoot;
            IReadOnlyList<string> models = await _ollama.TagsAsync(root, ct);
            if (models.Any(model => SameName(model, variantName)))
            {
                throw new ModelLabException(ModelLabFailure.Conflict, $"{machine.Name} already has a model named {variantName}.");
            }

            // Ollama downloads a base it does not have. A variant is only ever made from a model that is already installed.
            if (!models.Any(model => SameName(model, baseName)))
            {
                throw new ModelLabException(ModelLabFailure.NotFound, $"{machine.Name} has no model named {baseName}.");
            }

            await _ollama.CreateAsync(root, variantName, baseName, parameters, system, ct);
            var variant = new ModelLabVariant(
                Guid.NewGuid().ToString("N"),
                variantName,
                machine.Name,
                baseName,
                SettingsKind,
                parameters,
                system,
                DateTimeOffset.UtcNow,
                await ToolsSupportedAsync(root, variantName, ct));

            try
            {
                _store.Add(variant);
            }
            catch
            {
                // The record could not be saved, so the model it stands for must not stay on the machine without one.
                await RemoveQuietlyAsync(root, variantName);
                throw;
            }

            return variant;
        }
        finally
        {
            _changes.Release();
        }
    }

    /// <summary>
    /// Deletes a variant: its model on the machine, then its record. Only variants in the lab's store can be deleted. A model the
    /// machine no longer has is not an error; its record is removed.
    /// </summary>
    public async Task DeleteAsync(string id, CancellationToken ct)
    {
        await _changes.WaitAsync(ct);
        try
        {
            ModelLabVariant variant = _store.Find(id) ?? throw new ModelLabException(ModelLabFailure.NotFound, "No variant has that id.");
            if (!_options.TryGetNode(variant.Node, out FleetNodeDefinition? node) || !IsTextOllama(node))
            {
                throw new ModelLabException(
                    ModelLabFailure.Conflict,
                    variant.Kind == SettingsKind
                        ? $"{variant.Node} is no longer a text machine in the saved settings, so its model cannot be deleted from here."
                        : $"Another engine serves {variant.Node} now. Delete the run that made this model, under Results: its models go with it.");
            }

            await _ollama.DeleteAsync(node.OllamaRoot, variant.Name, ct);
            _store.Remove(id);
        }
        finally
        {
            _changes.Release();
        }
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

    private FleetNodeDefinition TextNode(string? node)
    {
        if (string.IsNullOrWhiteSpace(node))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "node is required.");
        }

        string name = node.Trim();
        if (!_options.TryGetNode(name, out FleetNodeDefinition? machine) || !IsTextOllama(machine))
        {
            throw new ModelLabException(ModelLabFailure.NotFound, $"No text machine named {name} uses the Ollama API in the saved settings.");
        }

        return machine;
    }

    // Vision machines, OpenAI-compatible servers, Magnitude and Junie Local are not part of the lab.
    private static bool IsTextOllama(FleetNodeDefinition node) =>
        !node.Vision && node.IsOllama;

    /// <summary>Checks a model name the lab accepts, and returns it trimmed. Refused with a bad-request failure otherwise.</summary>
    internal static string ValidBaseName(string? model)
    {
        string value = (model ?? string.Empty).Trim();
        if (!BaseModelName.IsMatch(value))
        {
            throw new ModelLabException(ModelLabFailure.Invalid, "model must be an Ollama model name such as qwen2.5:7b.");
        }

        return value;
    }

    /// <summary>Checks a variant name the lab accepts (lab- prefix added when missing) and returns it trimmed. Refused with a bad-request failure otherwise.</summary>
    internal static string ValidVariantName(string? name)
    {
        string value = (name ?? string.Empty).Trim();
        if (!value.StartsWith(VariantPrefix, StringComparison.Ordinal))
        {
            value = VariantPrefix + value;
        }

        if (!VariantName.IsMatch(value))
        {
            throw new ModelLabException(
                ModelLabFailure.Invalid,
                "name must be lowercase letters, digits, dots, hyphens or underscores after lab-, with an optional :tag.");
        }

        return value;
    }

    // "lab-x" and "lab-x:latest" are the same model to Ollama.
    /// <summary>True when two Ollama model names are the same model.</summary>
    internal static bool SameName(string first, string second) =>
        string.Equals(WithTag(first), WithTag(second), StringComparison.Ordinal);

    private static string WithTag(string name) => name.Contains(':') ? name : name + DefaultTag;
}
