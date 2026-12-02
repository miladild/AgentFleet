using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class VisionModeTests
{
    // ---- Routing ----

    private sealed class RecordingClient : IChatClient
    {
        public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls.Add(messages.ToList());
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "hello")));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls.Add(messages.ToList());
            yield return new ChatResponseUpdate(ChatRole.Assistant, "hello");
            await Task.CompletedTask;
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private FleetRoutingChatClient Router(FleetConfig config, RecordingClient hub, RecordingClient vision)
    {
        FleetConfigStore store = ConfigStore();
        store.Save(config);
        FleetOptions options = Options(store);
        var targets = new List<FleetRouteTarget>
        {
            new(options.Nodes.Single(node => node.Fallback), hub)
        };
        if (options.Nodes.FirstOrDefault(node => node.Vision) is { } visionNode)
        {
            targets.Add(new FleetRouteTarget(visionNode, vision));
        }

        return new FleetRoutingChatClient(
            new RecordingClient(),
            targets,
            new FleetRouterServices(
                new FleetHealthMonitor(options, new Factory(new Machine("{\"models\":[]}"))),
                new FleetModeService(store),
                new FleetPlanModeService(store),
                new FleetPlanStore(Configuration()),
                new HashSet<string>(),
                new FleetActivityLog(),
                NullLogger.Instance));
    }

    private static List<ChatMessage> ImageQuestion() =>
    [
        new ChatMessage(ChatRole.User, new List<AIContent> { new TextContent("what is this?"), new DataContent(new byte[] { 1, 2, 3 }, "image/png") })
    ];

    private async Task RouteAsync(FleetRoutingChatClient router)
    {
        await foreach (ChatResponseUpdate _ in router.GetStreamingResponseAsync(ImageQuestion())) { }
    }

    private static string TextSentToModel(RecordingClient client)
    {
        IReadOnlyList<ChatMessage> sent = Assert.Single(client.Calls);
        return string.Join("\n", sent.SelectMany(message => message.Contents).OfType<TextContent>().Select(text => text.Text));
    }

    [Fact]
    public async Task An_image_to_an_off_vision_machine_becomes_a_note_and_the_vision_client_is_never_called()
    {
        var hub = new RecordingClient();
        var vision = new RecordingClient();
        FleetRoutingChatClient router = Router(Config(Hub(), Vision("off")), hub, vision);

        await RouteAsync(router);

        Assert.Empty(vision.Calls);
        string text = TextSentToModel(hub);
        Assert.Contains("turned off", text);
        Assert.Contains("visionMode", text);
        Assert.Contains("Set-FleetVision.ps1", text);
        Assert.DoesNotContain("no vision node configured", text);
        Assert.DoesNotContain(hub.Calls[0].SelectMany(message => message.Contents), content => content is DataContent);
    }

    [Theory]
    [InlineData("ondemand")]
    [InlineData("always")]
    public async Task An_image_to_a_vision_machine_that_is_on_reaches_it(string mode)
    {
        var hub = new RecordingClient();
        var vision = new RecordingClient();
        FleetRoutingChatClient router = Router(Config(Hub(), Vision(mode)), hub, vision);

        await RouteAsync(router);

        Assert.Single(vision.Calls);
        Assert.Empty(hub.Calls);
    }

    [Fact]
    public async Task With_no_vision_machine_at_all_the_image_gets_the_existing_note()
    {
        var hub = new RecordingClient();
        FleetRoutingChatClient router = Router(Config(Hub()), hub, new RecordingClient());

        await RouteAsync(router);

        string text = TextSentToModel(hub);
        Assert.Contains("no vision node configured", text);
        Assert.DoesNotContain("turned off", text);
    }
}
