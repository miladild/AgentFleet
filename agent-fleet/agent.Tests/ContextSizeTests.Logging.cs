using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace AgentFleet.Tests;

public sealed partial class ContextSizeTests
{
    [Fact]
    public async Task A_request_is_marked_as_following_a_shortening_only_when_the_fitter_shortened_it()
    {
        var logger = new RecordingLogger();
        ContextSizeChatClient client = LoggingClient(new Replies(), logger);

        await client.GetResponseAsync(Text(10_000)); // About 4000 tokens: well inside the window.
        Assert.Empty(logger.Logged);

        await client.GetResponseAsync(Outgrowing());
        string report = Assert.Single(logger.Logged, entry => entry.Text.Contains("succeeded")).Text;
        Assert.Contains("followed a shortening True", report);
    }

    [Fact]
    public async Task A_successful_request_returns_the_models_answer_and_logs_no_warning()
    {
        var inner = new Replies();
        var logger = new RecordingLogger();
        ContextSizeChatClient client = LoggingClient(inner, logger);

        ChatResponse plain = await client.GetResponseAsync(Text(10_000));
        ChatResponse shortened = await client.GetResponseAsync(Outgrowing());
        var streamed = new List<ChatResponseUpdate>();
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(Outgrowing()))
        {
            streamed.Add(update);
        }

        Assert.Same(inner.Reply, plain);
        Assert.Same(inner.Reply, shortened);
        Assert.Equal("answer", Assert.Single(streamed).Text);
        Assert.DoesNotContain(logger.Logged, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task A_streamed_request_that_followed_a_shortening_logs_one_success_line_and_no_warning()
    {
        var logger = new RecordingLogger();
        ContextSizeChatClient client = LoggingClient(new Replies(), logger);

        await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(Outgrowing()))
        {
        }

        string report = Assert.Single(logger.Logged, entry => entry.Text.Contains("succeeded")).Text;
        Assert.Contains("followed a shortening True", report);
        Assert.DoesNotContain(logger.Logged, entry => entry.Level == LogLevel.Warning);
    }
}
