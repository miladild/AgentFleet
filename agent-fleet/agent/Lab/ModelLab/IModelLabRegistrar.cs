namespace AgentFleet;

/// <summary>
/// Registers a GGUF file on this computer as a model on the hub's Ollama, and deletes the models the lab registered. The Ollama
/// machine is always the configured fallback node (the hub), never an address a caller names.
/// </summary>
internal interface IModelLabRegistrar
{
    /// <summary>
    /// Registers a GGUF file as a model on the hub's Ollama. The chat template, renderer, parser, parameters and system prompt are
    /// taken from an installed stock model, which must exist (it is needed for its chat template).
    /// </summary>
    /// <param name="kind">"baseline" for a file used as is, or "trained" for a file made by training.</param>
    /// <param name="name">The Ollama model name. The lab- prefix is added when missing.</param>
    /// <param name="ggufPath">The path of an existing .gguf file on this computer.</param>
    /// <param name="stockModel">An installed Ollama model the file's chat template is taken from.</param>
    /// <param name="ct">Cancels the request.</param>
    /// <returns>The record the lab kept for the new model.</returns>
    Task<ModelLabVariant> RegisterAsync(string kind, string name, string ggufPath, string stockModel, CancellationToken ct);

    /// <summary>
    /// Deletes a model the lab recorded: its model on the hub's Ollama, then its record. A name the lab does not have is not found.
    /// </summary>
    /// <param name="name">The Ollama model name as the lab recorded it. The lab- prefix is added when missing.</param>
    /// <param name="ct">Cancels the request.</param>
    Task DeleteAsync(string name, CancellationToken ct);
}
