using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>
/// A model that answers nothing and keeps the options of the last request it was sent, so a test can see what a wrapping
/// client asked for (the window size, the answer cap) after the request went through its public path.
/// </summary>
internal sealed class OptionsRecorder : ChatClientStub
{
    public ChatOptions? Last { get; private set; }

    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Last = options;
        return Task.FromResult(new ChatResponse());
    }

    // Found through the wrapping client, which passes a service request on to the client it wraps.
    public override object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
}

internal static class SentOptions
{
    /// <summary>Sends one request through the client and returns the options that reached the recorder it wraps.</summary>
    public static async Task<ChatOptions> SentOptionsAsync(this IChatClient client, IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        await client.GetResponseAsync(messages, options);
        OptionsRecorder recorder = client.GetService<OptionsRecorder>() ?? throw new InvalidOperationException("The client does not wrap an options recorder.");
        return recorder.Last ?? throw new InvalidOperationException("No request reached the options recorder.");
    }
}
