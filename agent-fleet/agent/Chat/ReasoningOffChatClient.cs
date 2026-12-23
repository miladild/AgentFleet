#pragma warning disable SCME0001 // Adding a field the client library does not know is marked experimental.
#pragma warning disable OPENAI001 // The reasoning effort setting is marked experimental; it is the one way to send "none".
using Microsoft.Extensions.AI;
using ChatCompletionOptions = OpenAI.Chat.ChatCompletionOptions;
using ChatReasoningEffortLevel = OpenAI.Chat.ChatReasoningEffortLevel;

namespace AgentFleet;

/// <summary>
/// Turns a Magnitude model's thinking off on every request, for a node whose thinking setting is off. Magnitude thinks by default
/// ("reasoning_effort" high) and takes "none" to answer directly; Ollama's native API gets the same through its think flag.
/// Strata takes the same effort, and is also told through its prompt template's own switch (chat_template_kwargs.enable_thinking).
/// Measured on the hub: without it a short question spent all of its tokens on thinking and returned no answer.
/// </summary>
/// <param name="inner">The model's client.</param>
/// <param name="templateSwitch">True to also send the prompt template's switch.</param>
internal sealed class ReasoningOffChatClient(IChatClient inner, bool templateSwitch = false) : DelegatingChatClient(inner)
{
    /// <summary>The reasoning effort that turns thinking off.</summary>
    public const string Off = NodeApi.ReasoningOff;

    /// <inheritdoc/>
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetResponseAsync(messages, WithThinkingOff(options, templateSwitch), cancellationToken);

    /// <inheritdoc/>
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        base.GetStreamingResponseAsync(messages, WithThinkingOff(options, templateSwitch), cancellationToken);

    /// <summary>
    /// A copy of the options whose OpenAI request carries reasoning_effort "none". A raw-options factory already set is kept and
    /// its result changed, so nothing else it sets is lost; an effort the caller already chose (in it or in the options) stays.
    /// </summary>
    internal static ChatOptions WithThinkingOff(ChatOptions? options, bool templateSwitch = false)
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
            if (templateSwitch && raw.ReasoningEffortLevel == new ChatReasoningEffortLevel(Off))
            {
                raw.Patch.Set("$.chat_template_kwargs"u8, BinaryData.FromString("{\"enable_thinking\":false}"));
            }

            return raw;
        };
        return copy;
    }
}
