using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed class OvernightTests : IDisposable
{
    private readonly ScratchFolder _scratch = new("fleet-overnight-");

    public void Dispose() => _scratch.Dispose();

    private FleetConfigStore Store(bool planMode)
    {
        string path = Path.Combine(_scratch.Path, $"fleet-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, $$"""
            { "triageModel": "t", "mode": "conservative", "planModeEnabled": {{(planMode ? "true" : "false")}},
              "nodes": [{ "name": "hub", "url": "http://127.0.0.1:11434/v1", "model": "m", "purpose": "", "fallback": true }], "tools": {} }
            """);
        return TestFleetConfig.Open(path);
    }

    [Theory]
    [InlineData(false, null, false)]
    [InlineData(true, null, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    public void A_chat_can_ask_for_plan_mode_for_itself_whatever_the_switch_says(bool globalSwitch, bool? requested, bool expected)
    {
        var requestContext = new FleetRequestContext();
        var service = new FleetPlanModeService(Store(globalSwitch), requestContext);

        using (requestContext.Push(new FleetRequestIdentity(Guid.NewGuid().ToString("D"), null, "vscode", PlanMode: requested)))
        {
            Assert.Equal(expected, service.Effective);
        }

        Assert.Equal(globalSwitch, service.Effective);
    }

    [Fact]
    public async Task The_plan_mode_request_is_read_from_the_run()
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/";
        byte[] body = System.Text.Encoding.UTF8.GetBytes($$"""
            { "threadId": "{{Guid.NewGuid():D}}", "runId": "r", "messages": [], "forwardedProps": { "fleetSurface": "vscode", "fleetPlanMode": true } }
            """);
        context.Request.Body = new MemoryStream(body);
        context.Request.ContentLength = body.Length;

        FleetRunRequest? run = await FleetRequestContext.ReadRunAsync(context.Request, default);

        Assert.True(run!.Identity.PlanMode);
        Assert.Equal("vscode", run.Identity.Surface);
    }

    private sealed class FailingFirst(Exception error) : ChatClientStub
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw error;

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            throw error;
#pragma warning disable CS0162 // An iterator needs a yield to be one.
            yield break;
#pragma warning restore CS0162
        }
    }

    private sealed class Answers(params string[] words) : ChatClientStub
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, string.Concat(words))));

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (string word in words)
            {
                await Task.Yield();
                yield return new ChatResponseUpdate(ChatRole.Assistant, word);
            }
        }
    }

    private (ResilientChatClient Client, FleetHealthMonitor Health) Resilient(IChatClient worker, IChatClient fallback)
    {
        FleetConfigStore store = Store(false);
        FleetOptions options = FleetOptions.Load(new ConfigurationBuilder().Build(), store);
        var health = new FleetHealthMonitor(options, NoHttp());
        FleetNodeDefinition node = options.Nodes[0];
        // Seen as ready, so the worker is tried first.
        health.MarkUnavailable(node.Name, "x");
        typeof(FleetHealthMonitor).GetField("_snapshots", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .GetValue(health)!.GetType().GetMethod("set_Item")!
            .Invoke(typeof(FleetHealthMonitor).GetField("_snapshots", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(health),
                [node.Name, new NodeHealthSnapshot(node.Name, node.Model, true, true, true, DateTimeOffset.UtcNow, null)]);
        return (new ResilientChatClient(worker, new FleetNodeContext(node, health, NullLogger.Instance), new FleetFallback(fallback)), health);
    }

    // Clients with the default handler, so a request sent through them would reach the network.
    private static TestHttpClientFactory NoHttp() => new(() => new HttpClientHandler(), infiniteTimeout: false);

    [Fact]
    public async Task A_chat_whose_machine_fails_before_its_first_word_is_answered_by_the_fallback()
    {
        (ResilientChatClient client, FleetHealthMonitor health) = Resilient(
            new FailingFirst(new HttpRequestException("connection refused")), new Answers("from ", "the hub"));

        var words = new List<string>();
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]))
        {
            words.Add(update.Text);
        }

        Assert.Equal("from the hub", string.Concat(words));
        Assert.False((await health.GetNodeAsync("hub")).Ready);
    }

    // Tries once more without the usual wait.
    private sealed class QuickRetry() : ClientRetryPolicy(maxRetries: 1)
    {
        protected override TimeSpan GetNextDelay(PipelineMessage message, int tryCount) => TimeSpan.Zero;
    }

    [Theory]
    [InlineData("dropped connection", true)]
    [InlineData("timeout", true)]
    [InlineData("409", true)]
    [InlineData("503", true)]
    [InlineData("400", false)]
    public async Task A_machine_reached_through_the_OpenAI_client_is_replaced_by_the_fallback_when_it_cannot_take_the_request(string failure, bool replaced)
    {
        var server = new ReplyHandler(_ => failure switch
        {
            "dropped connection" => throw new HttpRequestException("connection reset"),
            "timeout" => throw new TaskCanceledException("too slow"),
            _ => ReplyHandler.Response("""{"error":{"message":"no"}}""", status: Enum.Parse<HttpStatusCode>(failure))
        });
        IChatClient worker = OllamaNodeClient.Create(new OllamaNodeConnection(new Uri("http://127.0.0.1:18080/v1"), "m", NodeApi.OpenAi, 8192,
            TimeSpan.FromSeconds(10), Handler: server, RetryPolicy: new QuickRetry()), NullLogger.Instance);
        (ResilientChatClient client, _) = Resilient(worker, new Answers("from ", "the hub"));

        async Task<string> AskAsync() => (await client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]).ToChatResponseAsync()).Text;

        if (replaced)
        {
            Assert.Equal("from the hub", await AskAsync());
        }
        else
        {
            Assert.Equal(failure, (await Assert.ThrowsAsync<ClientResultException>(AskAsync)).Status.ToString());
        }
    }

    [Fact]
    public async Task A_worker_plan_failure_is_returned_instead_of_falling_back_to_the_hub()
    {
        (ResilientChatClient client, _) = Resilient(
            new FailingFirst(new HttpRequestException("worker unavailable")), new Answers("hub must not run this plan"));
        using var workspace = new WorkerWorkspaceSession(new WorkerSessionSetup("worker",
            new FleetWorkerWorkspaceConfig("worker", "agentfleet", "key", "SHA256:host", "/home/agentfleet/workspaces", "linux"),
            ScratchPaths.AnyExistingFolder, TimeSpan.FromSeconds(1)), NullLogger.Instance);
        using IDisposable scope = workspace.Enter();

        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "do work")])) { }
        });
    }

    // Answers, and keeps the messages it was sent.
    private sealed class Recording(string answer) : ChatClientStub
    {
        public List<ChatMessage[]> Sent { get; } = [];

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Sent.Add(messages.ToArray());
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Sent.Add(messages.ToArray());
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, answer);
        }
    }

    // Streams one word, then breaks.
    private sealed class BreaksAfterFirstWord : ChatClientStub
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, "half");
            throw new HttpRequestException("dropped");
        }
    }

    [Fact]
    public async Task A_failed_request_goes_to_the_fallback_with_a_note_and_the_machine_rests()
    {
        var hub = new Recording("from the hub");
        (ResilientChatClient client, FleetHealthMonitor health) = Resilient(new FailingFirst(new HttpRequestException("connection refused")), hub);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]);

        Assert.Equal("from the hub", response.Text);
        ChatMessage[] sent = Assert.Single(hub.Sent);
        Assert.Contains(sent, message => message.Text.Contains("Fleet failover note", StringComparison.Ordinal) &&
                                         message.Text.Contains("connection refused", StringComparison.Ordinal));
        Assert.Contains(sent, message => message.Text == "hi");
        Assert.False((await health.GetNodeAsync("hub")).Ready);
    }

    [Fact]
    public async Task A_model_that_cannot_use_tools_is_not_sent_to_the_fallback()
    {
        var hub = new Recording("wrong");
        (ResilientChatClient client, _) = Resilient(
            new FailingFirst(new OllamaSharp.Models.Exceptions.ModelDoesNotSupportToolsException("does not support tools")), hub);

        await Assert.ThrowsAsync<OllamaSharp.Models.Exceptions.ModelDoesNotSupportToolsException>(() =>
            client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));
        Assert.Empty(hub.Sent);
    }

    [Fact]
    public async Task A_stream_that_breaks_after_its_first_word_is_not_repeated_on_the_fallback()
    {
        var hub = new Recording("wrong");
        (ResilientChatClient client, _) = Resilient(new BreaksAfterFirstWord(), hub);

        var words = new List<string>();
        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]))
            {
                words.Add(update.Text);
            }
        });
        Assert.Equal(["half"], words);
        Assert.Empty(hub.Sent);
    }

    [Fact]
    public async Task An_empty_stream_marks_the_machine_as_failing()
    {
        (ResilientChatClient client, FleetHealthMonitor health) = Resilient(new Answers(), new Recording("wrong"));

        Assert.Empty(await Collect(client));
        NodeHealthSnapshot after = await health.GetNodeAsync("hub");
        Assert.False(after.Ready);
        Assert.Equal("empty_response", after.Failure);
    }

    [Fact]
    public async Task A_healthy_machine_streams_as_before() =>
        Assert.Equal("a b", string.Concat(await Collect(Resilient(new Answers("a", " b"), new Answers("wrong")).Client)));

    private static async Task<List<string>> Collect(IChatClient client)
    {
        var words = new List<string>();
        await foreach (ChatResponseUpdate update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "hi")]))
        {
            words.Add(update.Text);
        }

        return words;
    }

    [Fact]
    public async Task A_machine_that_timed_out_rests_even_though_its_probe_answers()
    {
        FleetConfigStore store = Store(false);
        FleetOptions options = FleetOptions.Load(new ConfigurationBuilder().Build(), store);
        var health = new FleetHealthMonitor(options, NoHttp());

        health.CoolDown("hub", "slow", TimeSpan.FromMinutes(10));

        NodeHealthSnapshot probed = await health.GetNodeAsync("hub", forceProbe: true);
        Assert.False(probed.Ready);
        Assert.Equal("slow", probed.Failure);

        health.Forget();
        Assert.NotEqual("slow", (await health.GetNodeAsync("hub", forceProbe: true)).Failure);
    }

    [Fact]
    public async Task A_parallel_group_waits_out_a_machines_short_rest_but_not_a_slow_machine()
    {
        static NodeHealthSnapshot[] Health(bool ready, string? failure) =>
            [new("worker", "m", ready, ready, ready, DateTimeOffset.UtcNow, failure)];

        // The wait is measured on the wall clock, and a loaded CI machine can stall for seconds between two probes: with a
        // five second budget this failed once on CI (the test took 12 s). The loop returns the moment a machine is ready,
        // so a long budget costs nothing.
        var probes = new List<bool>();
        bool recovered = await ParallelGroupRunner.WaitOutShortRestAsync(forceProbe =>
        {
            probes.Add(forceProbe);
            return Task.FromResult(probes.Count < 3 ? Health(false, "request_failed") : Health(true, null));
        }, TimeSpan.FromMinutes(5), TimeSpan.FromMilliseconds(1), default);
        Assert.True(recovered);
        Assert.Equal([false, true, true], probes);

        int slowChecks = 0;
        Assert.False(await ParallelGroupRunner.WaitOutShortRestAsync(_ => { slowChecks++; return Task.FromResult(Health(false, "slow")); },
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(1), default));
        Assert.Equal(1, slowChecks);

        Assert.False(await ParallelGroupRunner.WaitOutShortRestAsync(_ => Task.FromResult(Health(false, "request_failed")),
            TimeSpan.FromMilliseconds(30), TimeSpan.FromMilliseconds(5), default));
    }
}
