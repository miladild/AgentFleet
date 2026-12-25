using System.Text.Json;

namespace AgentFleet;

/// <summary>A text machine that uses the Ollama API, and the model it is configured to serve.</summary>
internal sealed record ModelLabMachine(string Node, string Model);

/// <summary>
/// A settings variant the lab made from an installed model. Only variants in the lab's store can be deleted through the lab.
/// </summary>
/// <param name="Id">The record's identifier.</param>
/// <param name="Name">The Ollama model name, starting with lab-.</param>
/// <param name="Node">The machine the variant lives on.</param>
/// <param name="BaseModel">The installed model it was made from.</param>
/// <param name="Kind">settings for a variant made by changing parameters.</param>
/// <param name="Parameters">The parameter values, as the caller sent them.</param>
/// <param name="System">The system prompt, or null.</param>
/// <param name="CreatedUtc">When the lab created the variant.</param>
/// <param name="ToolsSupported">Whether Ollama reports the tools capability for the variant.</param>
internal sealed record ModelLabVariant(
    string Id,
    string Name,
    string Node,
    string BaseModel,
    string Kind,
    Dictionary<string, JsonElement> Parameters,
    string? System,
    DateTimeOffset CreatedUtc,
    bool ToolsSupported);

/// <summary>The body of a request to create a variant.</summary>
internal sealed record ModelLabVariantRequest(
    string? Node,
    string? BaseModel,
    string? Name,
    Dictionary<string, JsonElement>? Parameters,
    string? System);

/// <summary>One setting as the page shows it: its name, kind, whether it reaches plan runs, and the reason.</summary>
internal sealed record ModelLabSettingView(string Name, string Kind, bool AffectsPlanRuns, string Note);

/// <summary>An installed model's own settings: its system prompt, parameters and capabilities, and the settings table.</summary>
internal sealed record ModelLabBase(
    string Node,
    string Model,
    string? System,
    IReadOnlyDictionary<string, object> Parameters,
    IReadOnlyList<string> Capabilities,
    IReadOnlyList<ModelLabSettingView> Settings);

/// <summary>What the lab failed on: a bad request, an unknown machine or model or variant, a name clash, or an Ollama failure.</summary>
internal enum ModelLabFailure
{
    /// <summary>The request is not valid. Answered 400.</summary>
    Invalid,

    /// <summary>The machine, model or variant does not exist. Answered 404.</summary>
    NotFound,

    /// <summary>The name is taken, or the variant's machine can no longer be reached through the settings. Answered 409.</summary>
    Conflict,

    /// <summary>Ollama failed or did not answer. Answered 502 with its message.</summary>
    Upstream,

    /// <summary>The request body is larger than the lab accepts. Answered 413.</summary>
    TooLarge,
}

/// <summary>A model lab failure, carrying the message the response shows.</summary>
internal sealed class ModelLabException(ModelLabFailure failure, string message, Exception? cause = null) : Exception(message, cause)
{
    /// <summary>The kind of failure, which decides the status code.</summary>
    public ModelLabFailure Failure { get; } = failure;
}
