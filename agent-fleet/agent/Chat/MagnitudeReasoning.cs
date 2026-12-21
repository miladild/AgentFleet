#pragma warning disable OPENAI001 // The reasoning effort setting is marked experimental; it is the one way to send "none".
using Microsoft.Extensions.AI;
using ChatCompletionOptions = OpenAI.Chat.ChatCompletionOptions;
using ChatReasoningEffortLevel = OpenAI.Chat.ChatReasoningEffortLevel;

namespace AgentFleet;

/// <summary>
/// Turns a Magnitude model's thinking off on every request, for a node whose thinking setting is off. Magnitude thinks by default
/// ("reasoning_effort" high) and takes "none" to answer directly; Ollama's native API gets the same through its think flag.
/// Measured on the hub: without it a short question spent all of its tokens on thinking and returned no answer.
/// </summary>
internal sealed class MagnitudeReasoning(IChatClient inner) : DelegatingChatClient(inner)
{
    /// <summary>The reasoning effort that turns thinking off.</summary>
    public const string Off = NodeApi.MagnitudeReasoningOff;

    /// <inheritdoc/>
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(messages, WithThinkingOff(options), cancellationToken);

    /// <inheritdoc/>
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(messages, WithThinkingOff(options), cancellationToken);

    /// <summary>
    /// A copy of the options whose OpenAI request carries reasoning_effort "none". A raw-options factory already set is kept and
    /// its result changed, so nothing else it sets is lost; an effort the caller already chose (in it or in the options) stays.
    /// </summary>
    internal static ChatOptions WithThinkingOff(ChatOptions? options)
    {
        ChatOptions copy = options?.Clone() ?? new ChatOptions();
        if (copy.Reasoning is not null)
        {
            return copy;
        }

        Func<IChatClient, object?>? earlier = copy.RawRepresentationFactory;
        copy.RawRepresentationFactory = client =>
        {
            ChatCompletionOptions raw = earlier?.Invoke(client) as ChatCompletionOptions ?? new ChatCompletionOptions();
            raw.ReasoningEffortLevel ??= new ChatReasoningEffortLevel(Off);
            return raw;
        };
        return copy;
    }
}
