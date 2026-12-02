using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// The plan runner's tier and role must reach the telemetry tags of the model call below the router, although the router
/// strips those settings from the request. The model at the bottom must still receive none of the runner settings.
/// These tests drive the real router over a real node chain (context sizing and telemetry) and read the spans it produces.
/// </summary>
public sealed class RunnerTelemetryRoutingTests : ContextTestBase
{
    private static readonly string[] SixRunnerKeys =
    [
        "fleet.runner.tier",
        "fleet.runner.machine",
        "fleet.runner.role",
        "fleet.runner.dispute",
        "fleet.runner.web",
        "fleet.runner.activity"
    ];

    private sealed record Call(string Text, string[] Keys, Activity? Span);

    // The inner model: records what each call carried and the span it ran under, and can hold a call open.
    private sealed class RecordingModel(Func<string, CancellationToken, Task>? hold = null) : IChatClient
    {
        public List<Call> Calls { get; } = [];

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            string text = string.Concat(messages.Select(message => message.Text));
            lock (Calls)
            {
                Calls.Add(new Call(text, options?.AdditionalProperties?.Keys.ToArray() ?? [], Activity.Current));
            }

            if (hold is not null)
            {
                await hold(text, cancellationToken);
            }

            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok"));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent((await GetResponseAsync(messages, options, cancellationToken)).Text)]);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private sealed class ModelInfo : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") });
    }

    private sealed class HttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new ModelInfo());
    }

    // A node as a live one is built, telemetry layer included: context sizing over the model, traced like the model call span.
    private static IChatClient Node(IChatClient model) => new ChatClientBuilder(
            new ContextSizeChatClient(model, new HttpClient(new ModelInfo()) { BaseAddress = new Uri("http://127.0.0.1/") },
                NullLogger.Instance, new ContextSizeSettings("synthetic-model", 8192, NodeName: "worker-a")))
        .UseOpenTelemetry(NullLoggerFactory.Instance, "AgentFleet.Model", client => client.EnableSensitiveData = false)
        .Build();

    private FleetRoutingChatClient Router(IChatClient node, out string machine)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FLEET_CONFIG_PATH"] = Path.Combine(Root, "fleet.config.json"),
                ["FLEET_PLANS_DIR"] = Path.Combine(Root, "plans"),
                ["HUB_OLLAMA_MODEL"] = "test-model"
            })
            .Build();
        var configStore = new FleetConfigStore(configuration);
        FleetOptions options = FleetOptions.Load(configuration, configStore);
        machine = options.Nodes[0].Name;
        return new FleetRoutingChatClient(
            node,
            [new FleetRouteTarget(options.Nodes[0], node)],
            new FleetRouterServices(
                new FleetHealthMonitor(options, new HttpFactory()),
                new FleetModeService(configStore),
                new FleetPlanModeService(configStore),
                new FleetPlanStore(configuration),
                new HashSet<string>(),
                new FleetActivityLog(),
                NullLogger.Instance),
            Journal);
    }

    private static ChatOptions RunnerOptions(string tier, string role, string machine) => new()
    {
        AdditionalProperties = new AdditionalPropertiesDictionary
        {
            [FleetRoutingChatClient.RunnerTierKey] = tier,
            [FleetRoutingChatClient.RunnerMachineKey] = machine,
            [FleetRoutingChatClient.RunnerRoleKey] = role,
            [FleetRoutingChatClient.RunnerDisputeKey] = true,
            [FleetRoutingChatClient.RunnerWebKey] = true,
            [StepToolActivity.Key] = new StepToolActivity()
        }
    };

    // A call with a tool result in it goes straight to the fallback node, so a plain call needs no triage round.
    private static ChatMessage[] PlainCall(string text) =>
    [
        new(ChatRole.User, text),
        new(ChatRole.Tool, [new FunctionResultContent("call-1", "ok")])
    ];

    private static ChatMessage[] RunnerCall(string text) => [new(ChatRole.User, text)];

    private static async Task CallAsync(IChatClient client, IEnumerable<ChatMessage> messages, ChatOptions? options, bool streaming)
    {
        if (streaming)
        {
            await foreach (ChatResponseUpdate _ in client.GetStreamingResponseAsync(messages, options)) { }
        }
        else
        {
            await client.GetResponseAsync(messages, options);
        }
    }

    private static Call Single(RecordingModel model, string marker) =>
        Assert.Single(model.Calls, call => call.Text.Contains(marker, StringComparison.Ordinal));

    private static IDisposable ListenToAllActivities()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_model_span_of_a_runner_call_is_tagged_with_its_tier_and_role(bool streaming)
    {
        using IDisposable listening = ListenToAllActivities();
        using IDisposable scope = Scope(NewContextId());
        var model = new RecordingModel();
        FleetRoutingChatClient router = Router(Node(model), out string machine);

        await CallAsync(router, RunnerCall("heavy-call"), RunnerOptions("heavy", PlanRunnerToolPolicy.StepReviewRole, machine), streaming);

        Activity? span = Single(model, "heavy-call").Span;
        Assert.NotNull(span);
        Assert.Equal("heavy", span.GetTagItem("fleet.tier"));
        Assert.Equal(PlanRunnerToolPolicy.StepReviewRole, span.GetTagItem("fleet.role"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_model_below_the_router_receives_none_of_the_six_runner_settings(bool streaming)
    {
        using IDisposable scope = Scope(NewContextId());
        var model = new RecordingModel();
        FleetRoutingChatClient router = Router(Node(model), out string machine);

        await CallAsync(router, RunnerCall("strip-call"), RunnerOptions("heavy", PlanRunnerToolPolicy.StepReviewRole, machine), streaming);

        Call call = Single(model, "strip-call");
        Assert.DoesNotContain(call.Keys, key => SixRunnerKeys.Contains(key));
    }

    [Fact]
    public async Task Two_overlapping_runner_calls_keep_their_own_tags_and_a_plain_call_beside_them_has_none()
    {
        using IDisposable listening = ListenToAllActivities();
        using IDisposable scope = Scope(NewContextId());
        var model = new RecordingModel(async (_, cancellationToken) => await Task.Delay(50, cancellationToken));
        IChatClient node = Node(model);
        FleetRoutingChatClient router = Router(node, out string machine);

        await Task.WhenAll(
            CallAsync(router, RunnerCall("parallel-heavy"), RunnerOptions("heavy", "role-one", machine), streaming: false),
            CallAsync(router, RunnerCall("parallel-light"), RunnerOptions("light", "role-two", machine), streaming: true),
            CallAsync(router, PlainCall("parallel-plain"), null, streaming: false));

        Activity? heavy = Single(model, "parallel-heavy").Span;
        Activity? light = Single(model, "parallel-light").Span;
        Activity? plain = Single(model, "parallel-plain").Span;
        Assert.Equal("heavy", heavy?.GetTagItem("fleet.tier"));
        Assert.Equal("role-one", heavy?.GetTagItem("fleet.role"));
        Assert.Equal("light", light?.GetTagItem("fleet.tier"));
        Assert.Equal("role-two", light?.GetTagItem("fleet.role"));
        Assert.Null(plain?.GetTagItem("fleet.tier"));
        Assert.Null(plain?.GetTagItem("fleet.role"));
    }

    [Fact]
    public async Task A_plain_call_started_while_a_runner_call_is_held_open_gets_no_tags()
    {
        using IDisposable listening = ListenToAllActivities();
        using IDisposable scope = Scope(NewContextId());
        var reached = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var model = new RecordingModel(async (text, _) =>
        {
            if (text.Contains("held-runner", StringComparison.Ordinal))
            {
                reached.TrySetResult();
                await release.Task;
            }
        });
        IChatClient node = Node(model);
        FleetRoutingChatClient router = Router(node, out string machine);

        Task runner = CallAsync(router, RunnerCall("held-runner"), RunnerOptions("heavy", "held-role", machine), streaming: false);
        await reached.Task;

        // Started on the same flow while the runner call is still inside the model: it goes straight to the node, without the router.
        await node.GetResponseAsync(RunnerCall("plain-direct"));
        await CallAsync(router, PlainCall("plain-through-router"), null, streaming: false);
        release.SetResult();
        await runner;

        Assert.Null(Single(model, "plain-direct").Span?.GetTagItem("fleet.tier"));
        Assert.Null(Single(model, "plain-direct").Span?.GetTagItem("fleet.role"));
        Assert.Null(Single(model, "plain-through-router").Span?.GetTagItem("fleet.tier"));
        Assert.Equal("heavy", Single(model, "held-runner").Span?.GetTagItem("fleet.tier"));
    }

    // The other node shape (an OpenAI-compatible server) has the telemetry client as its model-facing layer instead of context sizing.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_openai_node_path_tags_the_runner_tier_and_role_as_well(bool streaming)
    {
        using IDisposable listening = ListenToAllActivities();
        using IDisposable scope = Scope(NewContextId());
        var model = new RecordingModel();
        IChatClient node = new ChatClientBuilder(new NodeTelemetryChatClient(model, "worker-a", "synthetic-model"))
            .UseOpenTelemetry(NullLoggerFactory.Instance, "AgentFleet.Model", client => client.EnableSensitiveData = false)
            .Build();
        FleetRoutingChatClient router = Router(node, out string machine);

        await CallAsync(router, RunnerCall("openai-heavy"), RunnerOptions("heavy", "openai-role", machine), streaming);

        Activity? span = Single(model, "openai-heavy").Span;
        Assert.Equal("heavy", span?.GetTagItem("fleet.tier"));
        Assert.Equal("openai-role", span?.GetTagItem("fleet.role"));
        Assert.Equal("worker-a", span?.GetTagItem("fleet.node"));
    }

    [Fact]
    public async Task A_call_after_a_runner_call_is_not_tagged_with_its_tier()
    {
        using IDisposable listening = ListenToAllActivities();
        using IDisposable scope = Scope(NewContextId());
        var model = new RecordingModel();
        IChatClient node = Node(model);
        FleetRoutingChatClient router = Router(node, out string machine);

        await CallAsync(router, RunnerCall("before-runner"), RunnerOptions("heavy", "after-role", machine), streaming: false);
        await CallAsync(router, PlainCall("after-plain"), null, streaming: false);
        await node.GetResponseAsync(RunnerCall("after-direct"));

        Assert.Equal("heavy", Single(model, "before-runner").Span?.GetTagItem("fleet.tier"));
        Assert.Null(Single(model, "after-plain").Span?.GetTagItem("fleet.tier"));
        Assert.Null(Single(model, "after-plain").Span?.GetTagItem("fleet.role"));
        Assert.Null(Single(model, "after-direct").Span?.GetTagItem("fleet.tier"));
        Assert.Null(Single(model, "after-direct").Span?.GetTagItem("fleet.role"));
    }
}
