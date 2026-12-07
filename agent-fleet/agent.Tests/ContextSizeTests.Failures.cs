using System.Net;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace AgentFleet.Tests;

public sealed partial class ContextSizeTests
{
    [Fact]
    public async Task A_failed_request_is_reported_once_with_its_status_and_the_error_is_rethrown_as_it_was()
    {
        var failure = new HttpRequestException("Response status code does not indicate success: 500 (Internal Server Error).", null, HttpStatusCode.InternalServerError);
        var logger = new RecordingLogger();
        ContextSizeChatClient client = LoggingClient(new Replies(failure), logger);

        HttpRequestException thrown = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetResponseAsync(Outgrowing()));

        Assert.Same(failure, thrown);
        string warning = Assert.Single(logger.Logged, entry => entry.Level == LogLevel.Warning).Text;
        Assert.Contains("HTTP status 500", warning);
        Assert.Contains("followed a shortening True", warning);
        Assert.Contains("HttpRequestException: Response status code does not indicate success: 500", warning);
    }

    [Fact]
    public async Task A_failed_request_reports_how_much_of_its_start_the_request_before_it_shared()
    {
        List<ChatMessage> first =
        [
            new(ChatRole.System, "You carry out one plan step."),
            new(ChatRole.User, "Implement the holidays."),
            new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c0", "read_file", new Dictionary<string, object?> { ["path"] = "src/a.ts" })]),
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c0", "first file")]),
            new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "read_file", new Dictionary<string, object?> { ["path"] = "src/b.ts" })]),
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", "second file")])
        ];

        // The second request keeps the first three messages and changes the fourth.
        List<ChatMessage> second = [.. first];
        second[3] = new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c0", "a different first file")]);
        var logger = new RecordingLogger();
        ContextSizeChatClient client = LoggingClient(new Replies(null, new HttpRequestException("Bad gateway.", null, HttpStatusCode.BadGateway)), logger);

        await client.GetResponseAsync(first);
        Assert.Empty(logger.Logged);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetResponseAsync(second));

        string warning = Assert.Single(logger.Logged).Text;
        Assert.Contains("shared prefix 3 of 6 messages", warning);
        Assert.Contains("HTTP status 502", warning);
        Assert.Contains("previous request", warning);
        Assert.Contains("followed a shortening False", warning);
    }

    [Fact]
    public async Task A_stream_that_fails_partway_is_reported_once_and_the_error_is_rethrown_as_it_was()
    {
        var failure = new HttpRequestException("The response ended early.", null, HttpStatusCode.InternalServerError);
        var logger = new RecordingLogger();
        ContextSizeChatClient client = LoggingClient(new BreaksMidStream(failure), logger);
        var received = new List<ChatResponseUpdate>();

        HttpRequestException thrown = await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync(Text(10_000)))
            {
                received.Add(update);
            }
        });

        Assert.Same(failure, thrown);
        Assert.Single(received);
        string warning = Assert.Single(logger.Logged, entry => entry.Level == LogLevel.Warning).Text;
        Assert.Contains("HTTP status 500", warning);
    }

    [Fact]
    public async Task A_stream_that_fails_before_its_first_update_is_reported_once()
    {
        var failure = new HttpRequestException("Connection refused.", null, HttpStatusCode.ServiceUnavailable);
        var logger = new RecordingLogger();
        ContextSizeChatClient client = LoggingClient(new Replies(failure), logger);

        HttpRequestException thrown = await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(Text(10_000)))
            {
            }
        });

        Assert.Same(failure, thrown);
        string warning = Assert.Single(logger.Logged, entry => entry.Level == LogLevel.Warning).Text;
        Assert.Contains("HTTP status 503", warning);
    }

    [Fact]
    public async Task A_request_the_caller_cancels_is_not_reported_as_a_failure()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var logger = new RecordingLogger();
        ContextSizeChatClient client = LoggingClient(new Replies(new OperationCanceledException(cancelled.Token)), logger);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetResponseAsync(Text(10_000), null, cancelled.Token));

        Assert.DoesNotContain(logger.Logged, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task A_timeout_of_the_http_client_is_reported_as_a_failure()
    {
        var timeout = new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout elapsing.");
        var logger = new RecordingLogger();
        ContextSizeChatClient client = LoggingClient(new Replies(timeout), logger);

        TaskCanceledException thrown = await Assert.ThrowsAsync<TaskCanceledException>(() => client.GetResponseAsync(Text(10_000)));

        Assert.Same(timeout, thrown);
        string warning = Assert.Single(logger.Logged, entry => entry.Level == LogLevel.Warning).Text;
        Assert.Contains("HTTP status none", warning);
        Assert.Contains("TaskCanceledException", warning);
    }

    [Theory]
    [InlineData(null, OllamaNodeClient.DefaultContextLength)]
    [InlineData("16384", 16384)]
    [InlineData("12", OllamaNodeClient.DefaultContextLength)]
    [InlineData("lots", OllamaNodeClient.DefaultContextLength)]
    public void The_default_can_be_set_by_environment(string? value, int expected) =>
        Assert.Equal(expected, OllamaNodeClient.ConfiguredDefault(value));

    [Fact]
    public void An_ollama_failure_is_an_outage_but_a_model_without_tools_is_not()
    {
        Assert.True(MachineAssignment.IsTransient(new OllamaSharp.Models.Exceptions.OllamaException("llama runner process has terminated")));
        Assert.False(MachineAssignment.IsTransient(new OllamaSharp.Models.Exceptions.ModelDoesNotSupportToolsException("does not support tools")));
    }
}
