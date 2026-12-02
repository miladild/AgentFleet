using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>
/// Base fake for a chat client. Every member throws or returns nothing unless a test overrides it,
/// so a fake only spells out the calls it actually answers.
/// </summary>
internal abstract class ChatClientStub : IChatClient
{
    /// <summary>
    /// Answers a non-streaming request. Fakes that only stream leave this unimplemented.
    /// </summary>
    public virtual Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>
    /// Answers a streaming request. Fakes that only answer whole responses leave this unimplemented.
    /// </summary>
    public virtual IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    /// <summary>
    /// Reports no optional service, so the code under test takes its default path.
    /// </summary>
    public virtual object? GetService(Type serviceType, object? serviceKey = null) => null;

    /// <summary>
    /// Releases nothing, because a fake holds no unmanaged resources.
    /// </summary>
    public virtual void Dispose()
    {
    }
}
