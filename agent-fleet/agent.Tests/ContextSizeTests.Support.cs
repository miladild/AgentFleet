using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class ContextSizeTests
{
    private sealed class Show(string json) : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Nothing : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse());

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static ContextSizeChatClient Client(string showJson, int wanted, out Show handler)
    {
        handler = new Show(showJson);
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://node:11434/") };
        return new ContextSizeChatClient(new Nothing(), http, NullLogger.Instance, new ContextSizeSettings("m", wanted));
    }

    private static IReadOnlyList<ChatMessage> Text(int characters) => [new ChatMessage(ChatRole.User, new string('x', characters))];

    private sealed class Reports(params long[] promptTokens) : IChatClient
    {
        public readonly List<int> Sizes = [];
        public Action<IReadOnlyList<ChatMessage>>? Seen;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Seen?.Invoke(messages.ToList());
            Sizes.Add((int)options!.AdditionalProperties!["num_ctx"]!);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"answer {Sizes.Count}"))
            {
                Usage = new UsageDetails { InputTokenCount = promptTokens[Sizes.Count - 1] }
            });
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent(response.Text), new UsageContent(response.Usage!)]);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static ContextSizeChatClient Client(IChatClient inner) =>
        new(inner, new HttpClient(new Show("{}")) { BaseAddress = new Uri("http://node:11434/") }, NullLogger.Instance, new ContextSizeSettings("m", 32768));

    internal static void AssertCallsAreWholeAndAnswered(IReadOnlyList<ChatMessage> sent, IReadOnlyList<ChatMessage> original)
    {
        Dictionary<string, FunctionCallContent> originalCalls = original.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToDictionary(call => call.CallId);
        FunctionCallContent[] calls = sent.SelectMany(message => message.Contents).OfType<FunctionCallContent>().ToArray();
        FunctionResultContent[] results = sent.SelectMany(message => message.Contents).OfType<FunctionResultContent>().ToArray();
        Assert.NotEmpty(calls);
        foreach (FunctionCallContent call in calls)
        {
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(originalCalls[call.CallId].Arguments), System.Text.Json.JsonSerializer.Serialize(call.Arguments));
            Assert.Contains(results, result => result.CallId == call.CallId);
        }

        foreach (FunctionResultContent result in results)
        {
            Assert.Contains(calls, call => call.CallId == result.CallId);
        }
    }

    private static void AddRounds(List<ChatMessage> conversation, int rounds, string prefix, int resultLength)
    {
        for (int round = 0; round < rounds; round++)
        {
            string callId = $"{prefix}{round}";
            conversation.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(callId, "run_command", new Dictionary<string, object?> { ["command"] = "npm test" })]));
            conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent(callId, "Exit code: 1 " + new string('r', resultLength))]));
        }
    }

    // The check follow-up a plan step gets after a failed round: the raw check output, then the failing tests as written.
    private static ChatMessage CheckFollowUp(int round, int outputLength) =>
        new(ChatRole.User, $"Round {round}: the approved check did not pass yet. " + new string('o', outputLength) + "\n" + WhereItFailed + "\n    it fails in round " + round + " " + CheckMarker);

    private static int FirstDifference(IReadOnlyList<ChatMessage> before, IReadOnlyList<ChatMessage> after)
    {
        static string Key(ChatMessage message) => message.Role + "|" + string.Join("|", message.Contents.Select(content => content switch
        {
            TextContent text => text.Text,
            FunctionCallContent call => call.Name + System.Text.Json.JsonSerializer.Serialize(call.Arguments),
            FunctionResultContent result => result.Result?.ToString(),
            _ => content.GetType().Name
        }));

        int shared = Math.Min(before.Count, after.Count);
        for (int index = 0; index < shared; index++)
        {
            if (Key(before[index]) != Key(after[index]))
            {
                return index;
            }
        }

        return shared;
    }

    private sealed class Entries : ILogger
    {
        public List<(LogLevel Level, string Text)> Logged { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Logged.Add((logLevel, formatter(state, exception)));
    }

    // Answers every call with the same reply, except that a turn holding an exception makes that call throw it.
    private sealed class Replies(params Exception?[] turns) : IChatClient
    {
        public readonly ChatResponse Reply = new(new ChatMessage(ChatRole.Assistant, "answer")) { Usage = new UsageDetails { InputTokenCount = 1000 } };
        private int _calls;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Exception? turn = _calls < turns.Length ? turns[_calls] : null;
            _calls++;
            return turn is null ? Task.FromResult(Reply) : Task.FromException<ChatResponse>(turn);
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent(response.Text), new UsageContent(response.Usage!)]);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    // Streams one update and then fails, as a model server does when it drops the connection after its first words.
    private sealed class BreaksMidStream(Exception failure) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "first words");
            throw failure;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    // Far more than the window holds, so the fitter has to shorten it.
    private static List<ChatMessage> Outgrowing()
    {
        List<ChatMessage> conversation = [new(ChatRole.System, "You carry out one plan step."), new(ChatRole.User, "Implement the holidays. " + new string('t', 2_000))];
        for (int round = 0; round < 20; round++)
        {
            conversation.Add(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent($"c{round}", "write_file", new Dictionary<string, object?> { ["path"] = "src/a.ts", ["content"] = new string('w', 3_000) })]));
            conversation.Add(new ChatMessage(ChatRole.Tool, [new FunctionResultContent($"c{round}", new string('r', 4_000))]));
        }

        return conversation;
    }

    private static ContextSizeChatClient LoggingClient(IChatClient inner, Entries logger) =>
        new(inner, new HttpClient(new Show("{}")) { BaseAddress = new Uri("http://node:11434/") }, logger, new ContextSizeSettings("m", 32768));
}
