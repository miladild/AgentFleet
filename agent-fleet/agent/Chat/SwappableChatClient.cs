using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>
/// A chat client whose inner client can be replaced while the backend runs. The router is built from
/// the machines in fleet.config.json; when they change, a new router is built and swapped in here, so
/// the next request uses the new machines. A request already streaming keeps the client it started
/// with, and the old one is disposed a while later rather than cut off mid-answer.
/// </summary>
internal sealed class SwappableChatClient : IChatClient
{
    private static readonly TimeSpan RetireDelay = TimeSpan.FromMinutes(15);

    private volatile IChatClient _current;

    /// <summary>Starts with the given client as the current one.</summary>
    public SwappableChatClient(IChatClient initial) => _current = initial;

    /// <summary>Makes the next client current. The previous one is disposed after a delay, so requests already running on it finish.</summary>
    public void Swap(IChatClient next)
    {
        IChatClient previous = Interlocked.Exchange(ref _current, next);
        if (!ReferenceEquals(previous, next))
        {
            Retire.Later(previous, RetireDelay);
        }
    }

    /// <summary>Sends the request to the client that is current when the call starts.</summary>
    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _current.GetResponseAsync(messages, options, cancellationToken);

    /// <summary>Streams the request from the client that is current when the call starts.</summary>
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        _current.GetStreamingResponseAsync(messages, options, cancellationToken);

    /// <summary>Returns this wrapper for its own type and passes every other lookup to the current client.</summary>
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(SwappableChatClient) ? this : _current.GetService(serviceType, serviceKey);

    /// <summary>Disposes the current client.</summary>
    public void Dispose() => _current.Dispose();
}
