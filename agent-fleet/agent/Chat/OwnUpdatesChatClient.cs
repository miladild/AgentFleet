using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Hands out a copy of every streamed update, so that what the caller writes on an update does not reach the clients inside this one.
/// The framework's agent marks each streamed update with a conversation id of its own. The tool loop inside had kept the same objects,
/// read the mark as a sign that the model's service keeps the conversation, and sent the model only the tool's result, without the
/// question or anything before it.
/// </summary>
internal sealed class OwnUpdatesChatClient(IChatClient inner) : DelegatingChatClient(inner)
{
    /// <inheritdoc/>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            yield return update.Clone();
        }
    }
}
