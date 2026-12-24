using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Watches a model that was asked to run on the processor alone (see ContextSizeSettings.ProcessorOnly) because an engine beside it
/// needs the graphics card to itself. After each answer it reads what the Ollama holds in graphics memory. A model that sits on the
/// card after all (an Ollama that does not honour the setting) is unloaded at once, and every later question is refused with the
/// reason, so whoever asks (the router's triage) goes on without it. A model that stays on the processor costs one short local call
/// per answer. Something else found on the card is unloaded too, but does not stop this model.
/// </summary>
/// <param name="inner">The model's client.</param>
/// <param name="model">The model's name, as the configuration spells it.</param>
/// <param name="guard">The guard that reads the Ollama and unloads what holds the card.</param>
/// <param name="ollamaRoot">The Ollama's root address.</param>
/// <param name="logger">Where a model found on the card is logged.</param>
internal sealed class ProcessorOnlyChatClient(IChatClient inner, string model, GraphicsCardGuard guard, Uri ollamaRoot, ILogger logger) : DelegatingChatClient(inner)
{
    private volatile string? _refusal;

    /// <inheritdoc/>
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        ThrowIfRefused();
        ChatResponse response = await base.GetResponseAsync(messages, options, cancellationToken);
        await CheckAsync(cancellationToken);
        return response;
    }

    /// <inheritdoc/>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ThrowIfRefused();
        await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            yield return update;
        }

        await CheckAsync(cancellationToken);
    }

    private void ThrowIfRefused()
    {
        if (_refusal is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }
    }

    // Reads the Ollama afresh: the answer just given is what may have put the model on the card, so a clear answer from a moment ago
    // proves nothing.
    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        if (guard.LabJobAsksOllama(ollamaRoot))
        {
            // The model on the card belongs to the lab job, which unloads it itself.
            return;
        }

        CardVerdict verdict = await guard.EnsureClearAsync(ollamaRoot, cancellationToken, trustRecent: false);
        if (verdict.Unloaded.Count == 0 && verdict.Clear)
        {
            return;
        }

        string names = string.Join(", ", verdict.Unloaded);
        if (!verdict.Clear)
        {
            _refusal = $"The routing model could not be kept off the graphics card: {verdict.Reason}";
            logger.LogError("{Reason}", _refusal);
        }
        else if (verdict.Unloaded.Any(loaded => EngineSwitch.SameModel(model, loaded)))
        {
            _refusal = $"The routing model was found in graphics memory although it was asked to run on the processor alone, so it was unloaded " +
                       "and is not used again until the fleet configuration is applied again or the backend is restarted.";
            logger.LogWarning("{Reason} Found: {Models}.", _refusal, names);
        }
        else
        {
            logger.LogWarning("Unloaded {Models} from the Ollama beside the engine: it held graphics memory, which the engine needs to itself.", names);
        }
    }
}
