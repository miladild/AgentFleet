using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>A Magnitude node's requests go out under Magnitude's own id for the model, which is the only name it loads by.</summary>
public sealed class MagnitudeModelClientTests
{
    private static readonly MagnitudeModels.Entry[] Listed =
    [
        new("local:qwen4-35b-a3b-cyber-q4_k_m:1ba5", "qwen4-cyber:35b-a3b-q4_K_M", 32768),
        new("local:qwen4-35b-a3b-q4_k_m:7a4c", "qwen4:35b-a3b-q4_K_M", 32768),
    ];

    private sealed class Recording(string model, Func<bool>? fail = null) : IChatClient
    {
        public string Model { get; } = model;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            fail?.Invoke() == true ? throw new InvalidOperationException("model_not_found") : Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Model)));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            if (fail?.Invoke() == true) throw new InvalidOperationException("model_not_found");
            yield return new ChatResponseUpdate(ChatRole.Assistant, Model);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [Theory]
    [InlineData("qwen4:35b-a3b-q4_K_M", "local:qwen4-35b-a3b-q4_k_m:7a4c")]
    [InlineData("QWEN4-CYBER:35B-A3B-Q4_K_M", "local:qwen4-35b-a3b-cyber-q4_k_m:1ba5")]
    [InlineData("local:qwen4-35b-a3b-q4_k_m:7a4c", "local:qwen4-35b-a3b-q4_k_m:7a4c")]
    [InlineData("not-on-the-server:7b", "not-on-the-server:7b")]
    public void The_configured_name_is_turned_into_magnitudes_id(string configured, string sent) =>
        Assert.Equal(sent, MagnitudeModelClient.ModelIdFor(configured, Listed));

    [Fact]
    public async Task Requests_name_the_id_and_the_list_is_read_once()
    {
        int reads = 0;
        using var client = new MagnitudeModelClient("qwen4:35b-a3b-q4_K_M", model => new Recording(model),
            _ => { reads++; return Task.FromResult<IReadOnlyList<MagnitudeModels.Entry>>(Listed); });

        ChatResponse first = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);
        string streamed = string.Concat(await client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]).Select(update => update.Text).ToListAsync());

        Assert.Equal("local:qwen4-35b-a3b-q4_k_m:7a4c", first.Text);
        Assert.Equal("local:qwen4-35b-a3b-q4_k_m:7a4c", streamed);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task A_failed_request_reads_the_list_again_next_time()
    {
        int reads = 0;
        bool failing = true;
        using var client = new MagnitudeModelClient("qwen4:35b-a3b-q4_K_M", model => new Recording(model, () => failing),
            _ => { reads++; return Task.FromResult<IReadOnlyList<MagnitudeModels.Entry>>(Listed); });

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]))
            {
            }
        });
        failing = false;
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task When_the_list_cannot_be_read_the_configured_name_is_sent_and_the_list_is_tried_again()
    {
        int reads = 0;
        using var client = new MagnitudeModelClient("qwen4:35b-a3b-q4_K_M", model => new Recording(model),
            _ => { reads++; throw new HttpRequestException("refused"); });

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.Equal("qwen4:35b-a3b-q4_K_M", response.Text);
        Assert.Equal(2, reads);
    }
}
