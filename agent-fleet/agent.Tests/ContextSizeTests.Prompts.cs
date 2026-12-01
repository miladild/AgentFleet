using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

public sealed partial class ContextSizeTests
{
    [Fact]
    public async Task A_prompt_that_filled_the_window_is_asked_again_with_a_bigger_one_and_later_prompts_get_more_room()
    {
        // 10000 characters is 4000 tokens by estimate, so 8192 is asked for; Ollama says the prompt filled it.
        var inner = new Reports(8000, 9000, 9000);
        ContextSizeChatClient client = Client(inner);

        ChatResponse answer = await client.GetResponseAsync(Text(10_000));

        Assert.Equal([8192, 16384], inner.Sizes);
        Assert.Equal("answer 2", answer.Text);
        Assert.True(client.Scale > 2);

        // The next request of the same size asks for the bigger window straight away.
        await client.GetResponseAsync(Text(10_000));
        Assert.Equal(16384, inner.Sizes[^1]);
    }

    [Fact]
    public async Task A_prompt_with_room_to_spare_is_not_asked_again_and_a_streamed_one_teaches_the_next_request()
    {
        var calm = new Reports(3000);
        await Client(calm).GetResponseAsync(Text(10_000));
        Assert.Equal([8192], calm.Sizes);

        var streamed = new Reports(8000, 9000);
        ContextSizeChatClient client = Client(streamed);
        await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(Text(10_000)))
        {
        }

        Assert.Equal([8192], streamed.Sizes); // too late to ask again
        await client.GetResponseAsync(Text(10_000));
        Assert.Equal(16384, streamed.Sizes[^1]);
    }
}
