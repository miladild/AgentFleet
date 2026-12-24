namespace AgentFleet;

/// <summary>One model a training job put into this computer's Ollama.</summary>
/// <param name="Kind">baseline (untrained export) or trained.</param>
/// <param name="Name">The Ollama model name, with the lab- prefix.</param>
/// <param name="ToolsSupported">True when Ollama reports the model can call tools, which plan runs need.</param>
internal sealed record ModelLabTrainedModel(string Kind, string Name, bool ToolsSupported);

/// <summary>Puts an exported GGUF file into the local Ollama as a lab variant, and removes it again.</summary>
internal interface IModelLabRegistrar
{
    /// <summary>
    /// Uploads the GGUF file and creates the model with the chat template and parameters of <paramref name="stockModel"/>,
    /// then records it as a lab variant of the given kind.
    /// </summary>
    Task<ModelLabTrainedModel> RegisterAsync(string kind, string name, string ggufPath, string stockModel, CancellationToken ct);

    /// <summary>The root address of the Ollama that models are registered in. Fails with the reason when the saved settings have none.</summary>
    Uri OllamaRoot();

    /// <summary>Deletes a model this registrar created, and its variant record. A missing model is not an error.</summary>
    Task DeleteAsync(string name, CancellationToken ct);
}
