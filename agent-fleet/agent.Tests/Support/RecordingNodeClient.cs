using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>
/// Stands in for one machine's chat client behind the router. It records the messages and options of every call and answers
/// "hello": whole, or streamed as "hel" then "lo". A test can make the stream fail before or after its first chunk.
/// </summary>
internal sealed class RecordingNodeClient : ChatClientStub
{
    public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];
    public List<ChatOptions?> Options { get; } = [];
    public bool FailAfterFirstChunk { get; set; }
    public bool FailBeforeFirstChunk { get; set; }

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Calls.Add(messages.ToList());
        Options.Add(options);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "hello")));
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Calls.Add(messages.ToList());
        Options.Add(options);
        if (FailBeforeFirstChunk)
        {
            throw new HttpRequestException("worker is offline");
        }

        yield return new ChatResponseUpdate(ChatRole.Assistant, "hel");
        if (FailAfterFirstChunk)
        {
            throw new IOException("worker stream disconnected");
        }

        yield return new ChatResponseUpdate(ChatRole.Assistant, "lo");
        await Task.CompletedTask;
    }
}
