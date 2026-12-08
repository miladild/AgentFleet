using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// FleetTelemetry keeps process-wide state (the live provider count, and listeners that see every activity in the process),
// so these tests run one after another with the other classes that register telemetry, not beside them.
[Collection(ContextTestBase.SqliteRecordCollection)]
public sealed class FleetTelemetryTests
{
    private sealed class Model(HttpStatusCode? failure = null) : ChatClientStub
    {
        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            if (failure is { } status) throw new HttpRequestException("synthetic failure", null, status);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new TextContent((await GetResponseAsync(messages, options, cancellationToken)).Text)]);
        }
    }

    private sealed class Shortener : IContextWindowFitter
    {
        public string Name => "test";
        public ValueTask<IReadOnlyList<ChatMessage>> FitAsync(IReadOnlyList<ChatMessage> messages, ChatOptions? options, int budgetTokens,
            double scale, CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<ChatMessage>>([messages[^1]]);
    }

    private static IChatClient Client(IChatClient model) => new ChatClientBuilder(
            new ContextSizeChatClient(model, new HttpClient(ReplyHandler.Fixed()) { BaseAddress = new Uri("http://127.0.0.1/") },
                NullLogger.Instance, new ContextSizeSettings("synthetic-model", 8192, Fitter: new Shortener(), NodeName: "worker-a")))
        .UseOpenTelemetry(NullLoggerFactory.Instance, "AgentFleet.Model", client => client.EnableSensitiveData = false)
        .Build();

    // ActivitySource listeners are process-wide: a listener added here also sees the spans of every other test class
    // running at the same time (a plan runner test starts plan.round spans, for one). Each test that inspects spans
    // starts its own root activity and keeps only the spans of that trace, so spans from other tests never count.
    private static Activity StartTestRoot()
    {
        Activity root = new Activity("telemetry-test-root").SetIdFormat(ActivityIdFormat.W3C).Start();
        root.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        return root;
    }

    private static ActivityListener ListenToTrace(ActivityTraceId traceId, List<Activity> stopped)
    {
        ActivityListener listener = new()
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.TraceId != traceId) return;
                lock (stopped) stopped.Add(activity);
            }
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    [Fact]
    public void With_telemetry_off_a_node_client_has_no_telemetry_layer()
    {
        IChatClient client = OllamaNodeClient.Create(new OllamaNodeConnection(new Uri("http://127.0.0.1:11434/v1"), "synthetic-model", "openai", 8192,
            TimeSpan.FromSeconds(30), NodeName: "worker-a"), NullLogger.Instance);

        Assert.Null(client.GetService<NodeTelemetryChatClient>());
    }

    [Fact]
    public void An_unknown_telemetry_setting_is_ignored_with_one_warning_and_does_not_stop_startup()
    {
        string folder = ScratchPaths.Unique("fleet-telemetry-bogus-");
        var logger = new RecordingLogger();
        ScratchProject.Run(folder, () =>
        {
            IDisposable? provider = null;
            Exception? thrown = Record.Exception(() => provider = FleetTelemetry.Configure("bogus", folder, logger));

            Assert.Null(thrown);
            Assert.Null(provider);
            Assert.False(FleetTelemetry.Enabled);
            Assert.False(Directory.Exists(folder));
            string warning = Assert.Single(logger.Warnings);
            Assert.Contains("off, file or otlp", warning);
        });
    }

    [Fact]
    public void Instrument_returns_the_same_instances_while_telemetry_is_off()
    {
        Assert.False(FleetTelemetry.Enabled);
        IChatClient client = new Model();
        AIAgent agent = new ChatClientAgent(client, name: "probe");

        Assert.Same(client, FleetTelemetry.Instrument(client, NullLoggerFactory.Instance));
        Assert.Same(agent, FleetTelemetry.Instrument(agent, new ServiceCollection().BuildServiceProvider()));
    }

    [Fact]
    public void Instrument_wraps_while_a_provider_is_alive_and_stops_when_it_is_disposed()
    {
        using ScratchFolder folder = new("fleet-telemetry-enabled-", ScratchTeardown.IfExists);
        IChatClient client = new Model();
        AIAgent agent = new ChatClientAgent(client, name: "probe");
        IServiceProvider services = new ServiceCollection().BuildServiceProvider();
        IDisposable provider = FleetTelemetry.Configure("file", folder)!;

        Assert.True(FleetTelemetry.Enabled);
        Assert.NotSame(client, FleetTelemetry.Instrument(client, NullLoggerFactory.Instance));
        Assert.NotSame(agent, FleetTelemetry.Instrument(agent, services));

        provider.Dispose();

        Assert.False(FleetTelemetry.Enabled);
        Assert.Same(client, FleetTelemetry.Instrument(client, NullLoggerFactory.Instance));
        Assert.Same(agent, FleetTelemetry.Instrument(agent, services));
    }

    [Fact]
    public void File_mode_writes_only_allow_listed_tags_and_caps_long_text()
    {
        using ScratchFolder folder = new("fleet-telemetry-allow-", ScratchTeardown.IfExists);
        using (FleetTelemetry.Configure("file", folder))
        {
            using Activity? span = FleetTelemetry.Source.StartActivity("allow-list probe", ActivityKind.Internal);
            Assert.NotNull(span);
            span.SetTag("gen_ai.input.messages", "private-x");
            span.SetTag("gen_ai.tool.call.arguments", "private-y");
            span.SetTag("gen_ai.tool.definitions", new string('d', 5000));
            span.SetTag("fleet.node", "n1");
            span.SetTag("gen_ai.usage.input_tokens", 7);
            span.SetTag("fleet.long_value", new string('x', 1000));
        }

        string text = string.Concat(Directory.GetFiles(folder, "telemetry-*.jsonl").Select(File.ReadAllText));
        Assert.DoesNotContain("private-x", text);
        Assert.DoesNotContain("private-y", text);
        Assert.DoesNotContain("gen_ai.tool.definitions", text);

        JsonElement tags = JsonDocument.Parse(text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Single(line => line.Contains("allow-list probe")))
            .RootElement.GetProperty("tags");
        Assert.Equal("n1", tags.GetProperty("fleet.node").GetString());
        Assert.Equal(7, tags.GetProperty("gen_ai.usage.input_tokens").GetInt32());
        string longValue = tags.GetProperty("fleet.long_value").GetString()!;
        Assert.True(longValue.Length <= 256 + "...".Length, $"length {longValue.Length}");
        Assert.EndsWith("...", longValue);
    }

    // The otlp mode registers the same processor ahead of its exporter; it is exercised here without starting an exporter.
    [Fact]
    public void The_allow_list_processor_drops_unlisted_tags_and_keeps_fleet_and_usage_tags()
    {
        using var source = new ActivitySource("AllowListProcessorTests");
        var stopped = new List<Activity>();
        using ActivityListener listener = new()
        {
            ShouldListenTo = item => item.Name == "AllowListProcessorTests",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity => stopped.Add(activity)
        };
        ActivitySource.AddActivityListener(listener);
        using Activity span = source.StartActivity("probe")!;
        span.SetTag("gen_ai.tool.definitions", new string('d', 5000));
        span.SetTag("gen_ai.input.messages", "private-x");
        span.SetTag("gen_ai.tool.description", "schema text");
        span.SetTag("gen_ai.tool.name", "list_directory");
        span.SetTag("fleet.node", "n1");
        span.SetTag("gen_ai.usage.input_tokens", 7);
        span.SetTag("fleet.long_value", new string('x', 1000));
        span.Stop();

        new FleetTelemetry.AllowListActivityProcessor().OnEnd(span);

        Assert.Null(span.GetTagItem("gen_ai.tool.definitions"));
        Assert.Null(span.GetTagItem("gen_ai.input.messages"));
        Assert.Null(span.GetTagItem("gen_ai.tool.description"));
        Assert.Equal("list_directory", span.GetTagItem("gen_ai.tool.name"));
        Assert.Equal("n1", span.GetTagItem("fleet.node"));
        Assert.Equal(7, span.GetTagItem("gen_ai.usage.input_tokens"));
        Assert.True(((string)span.GetTagItem("fleet.long_value")!).Length <= 256 + "...".Length);
        Assert.DoesNotContain(span.TagObjects, tag => tag.Key == "gen_ai.tool.definitions");
    }

    [Fact]
    public void Off_does_not_build_a_provider()
    {
        Assert.Null(FleetTelemetry.Configure(null, ScratchPaths.AnyExistingFolder));
        Assert.Null(FleetTelemetry.Configure("off", ScratchPaths.AnyExistingFolder));
    }

    [Fact]
    public async Task Model_call_span_has_fleet_tags_and_does_not_record_prompt_text()
    {
        const string marker = "unique-private-prompt-marker";
        var stopped = new List<Activity>();
        using Activity root = StartTestRoot();
        using ActivityListener listener = ListenToTrace(root.TraceId, stopped);
        ChatOptions options = new()
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                [FleetRoutingChatClient.RunnerTierKey] = "heavy",
                [FleetRoutingChatClient.RunnerRoleKey] = PlanRunnerToolPolicy.StepReviewRole
            }
        };

        Activity? round = FleetTelemetry.StartPlanRound(new PlanActivityTags("synthetic-plan", 1, 2, 3, 4, "worker-a", "worker-a"));
        await Client(new Model()).GetResponseAsync([new ChatMessage(ChatRole.User, new string('x', 20_000) + marker)], options);
        round?.Dispose();

        Activity span = Assert.Single(stopped, item => item.DisplayName == "chat");
        Assert.Equal("AgentFleet.Model", span.Source.Name);
        Activity roundSpan = Assert.Single(stopped, item => item.DisplayName == "plan.round");
        Assert.Equal(round?.SpanId, span.ParentSpanId);
        Assert.Equal("synthetic-plan", roundSpan.GetTagItem("fleet.plan_id"));
        Assert.Equal(1, roundSpan.GetTagItem("fleet.step_id"));
        Assert.Equal(2, roundSpan.GetTagItem("fleet.attempt"));
        Assert.Equal(3, roundSpan.GetTagItem("fleet.round"));
        Assert.Equal(4, roundSpan.GetTagItem("fleet.rung"));
        Assert.Equal("worker-a", span.GetTagItem("fleet.node"));
        Assert.Equal("synthetic-model", span.GetTagItem("fleet.model"));
        Assert.Equal(8192, span.GetTagItem("fleet.num_ctx"));
        Assert.Equal(true, span.GetTagItem("fleet.followed_trim"));
        Assert.Equal("heavy", span.GetTagItem("fleet.tier"));
        Assert.Equal(PlanRunnerToolPolicy.StepReviewRole, span.GetTagItem("fleet.role"));
        Assert.DoesNotContain(marker, string.Join(" ", span.TagObjects.Select(tag => tag.Value)));
    }

    [Fact]
    public async Task Model_failure_span_has_http_status()
    {
        var stopped = new List<Activity>();
        using Activity root = StartTestRoot();
        using ActivityListener listener = ListenToTrace(root.TraceId, stopped);

        await Assert.ThrowsAsync<HttpRequestException>(() => Client(new Model(HttpStatusCode.BadGateway))
            .GetResponseAsync([new ChatMessage(ChatRole.User, "hello")]));

        Assert.Equal("502", Assert.Single(stopped, item => item.DisplayName == "chat").GetTagItem("fleet.http_status"));
    }

    [Fact]
    public void File_exporter_writes_json_lines_and_uses_a_dated_file()
    {
        using ScratchFolder folder = new("fleet-telemetry-", ScratchTeardown.IfExists);
        string traceId;
        using (FleetTelemetry.Configure("file", folder))
        {
            using Activity root = StartTestRoot();
            traceId = root.TraceId.ToHexString();
            using Activity? round = FleetTelemetry.StartPlanRound(new PlanActivityTags("synthetic-plan", 1, 2, 3, 4, "worker-a", "worker-a"));
            using (Activity? check = FleetTelemetry.StartPlanCheck(new PlanActivityTags("synthetic-plan", 1, 2, 3, 4, "worker-a", "worker-a"))) { }
        }

        string file = Assert.Single(Directory.GetFiles(folder, "telemetry-????????.jsonl"));
        // Other test classes may start fleet spans while the provider is alive; only this test's trace is checked.
        JsonElement[] rows = File.ReadAllLines(file).Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .Where(row => row.GetProperty("trace_id").GetString() == traceId).ToArray();
        Assert.Equal(2, rows.Length);
        JsonElement roundRow = Assert.Single(rows, row => row.GetProperty("name").GetString() == "plan.round");
        JsonElement checkRow = Assert.Single(rows, row => row.GetProperty("name").GetString() == "plan.check");
        Assert.Equal("synthetic-plan", roundRow.GetProperty("tags").GetProperty("fleet.plan_id").GetString());
        Assert.Equal(roundRow.GetProperty("span_id").GetString(), checkRow.GetProperty("parent_span_id").GetString());
    }
}
