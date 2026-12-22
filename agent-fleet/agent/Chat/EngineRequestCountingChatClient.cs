using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// Counts each request a node's client sends while it is open (see EngineRequests), so an engine that is answering the fleet is
/// never turned off under it. A streamed answer counts until its stream has ended.
/// </summary>
internal sealed class EngineRequestCountingChatClient(IChatClient innerClient, EngineRequests requests, Uri endpoint)
    : DelegatingChatClient(innerClient)
{
    /// <summary>Sends the request, counted until the answer is in.</summary>
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        using (requests.Begin(endpoint))
        {
            return await base.GetResponseAsync(messages, options, cancellationToken);
        }
    }

    /// <summary>Streams the answer, counted until the stream has ended or the reader stopped reading it.</summary>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using (requests.Begin(endpoint))
        {
            await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, options, cancellationToken)
                               .WithCancellation(cancellationToken))
            {
                yield return update;
            }
        }
    }
}
