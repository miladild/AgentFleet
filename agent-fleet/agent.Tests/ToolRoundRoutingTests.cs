using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>Which machine takes a chat that has used tools: the one that asked for the tools of the latest question while they run, the routing model's pick for the next question.</summary>
public sealed class ToolRoundRoutingTests : ContextTestBase
{
    // The hub: picks the worker when it is asked to route, and answers chats itself.
    private sealed class Hub : ChatClientStub
    {
        public List<ChatMessage[]> Asked { get; } = [];
        public int Answered { get; private set; }

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Asked.Add([.. messages]);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, """{"node":"worker"}""")));
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Answered++;
            await Task.CompletedTask;
            yield return new ChatResponseUpdate(ChatRole.Assistant, "hub");
        }
    }

    private readonly Hub _hub = new();
    private readonly RecordingNodeClient _worker = new();

    private async Task AskAsync(params ChatMessage[] messages)
    {
        (FleetRoutingChatClient router, _) = RouterRig.Build(Root, "fleet.config.json", [_hub, _worker], FleetMode.Conservative, Journal);
        await foreach (ChatResponseUpdate _ in router.GetStreamingResponseAsync(messages)) { }
    }

    private static ChatMessage User(string text) => new(ChatRole.User, text);

    private static ChatMessage[] ToolRound(string id) =>
    [
        new(ChatRole.Assistant, [new FunctionCallContent(id, "read_file", new Dictionary<string, object?> { ["path"] = "a.txt" })]),
        new(ChatRole.Tool, [new FunctionResultContent(id, "the file's text")])
    ];

    [Fact]
    public async Task A_new_question_after_an_old_tool_round_is_routed_by_the_conversations_words()
    {
        await AskAsync([User("read a.txt"), .. ToolRound("c1"), new(ChatRole.Assistant, "It holds a list."), User("what does % do?")]);

        ChatMessage[] shown = Assert.Single(_hub.Asked);
        Assert.Equal(["read a.txt", "It holds a list.", "what does % do?"], shown.Select(message => message.Text));
        Assert.All(shown.SelectMany(message => message.Contents), content => Assert.IsType<TextContent>(content));
        Assert.Equal(0, _hub.Answered);
        Assert.Single(_worker.Calls);
    }

    [Fact]
    public async Task A_tool_round_of_a_machine_that_is_not_known_goes_on_at_the_hub_without_asking()
    {
        await AskAsync([User("read a.txt"), .. ToolRound("c1"), new(ChatRole.Assistant, "It holds a list."), User("and b.txt?"), .. ToolRound("c2")]);

        Assert.Empty(_hub.Asked);
        Assert.Equal(1, _hub.Answered);
        Assert.Empty(_worker.Calls);
    }

    [Theory]
    [InlineData(FleetTiers.Standard, 0, 2)]
    [InlineData(FleetTiers.Light, 1, 1)]
    public async Task Tool_results_go_back_to_the_machine_that_asked_for_them_unless_it_is_a_light_one(string tier, int answeredByHub, int answeredByWorker)
    {
        var worker = new ToolCaller();
        (FleetRoutingChatClient router, _) = RouterRig.Build(Root, "fleet.config.json", [_hub, worker], FleetMode.Conservative, Journal, workerTier: tier);
        await foreach (ChatResponseUpdate _ in router.GetStreamingResponseAsync([User("read a.txt")])) { }

        await foreach (ChatResponseUpdate _ in router.GetStreamingResponseAsync([User("read a.txt"), .. ToolRound(ToolCaller.CallId)])) { }

        Assert.Equal((answeredByHub, answeredByWorker), (_hub.Answered, worker.Answered));
        Assert.Single(_hub.Asked);
    }

    // A machine that answers with a tool call.
    private sealed class ToolCaller : ChatClientStub
    {
        public const string CallId = "w1";

        public int Answered { get; private set; }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Answered++;
            await Task.CompletedTask;
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent(CallId, "read_file")]);
        }
    }

    [Fact]
    public void Only_the_latest_calls_are_remembered_and_the_latest_machine_counts()
    {
        var owners = new ToolCallOwners();
        owners.Remember(["first", "again"], "worker");
        owners.Remember(["again"], "hub");
        Assert.Equal(("worker", "hub"), (owners.MachineOf("first"), owners.MachineOf("again")));

        owners.Remember(Enumerable.Range(0, ToolCallOwners.Kept).Select(number => $"c{number}"), "worker");

        Assert.Null(owners.MachineOf("first"));
        Assert.Equal("worker", owners.MachineOf("c0"));
    }

    [Fact]
    public async Task A_request_with_a_tool_result_and_no_question_is_warned_about()
    {
        var log = new RecordingLogger();
        (FleetRoutingChatClient router, _) = RouterRig.Build(Root, "fleet.config.json", [_hub, _worker], FleetMode.Conservative, Journal, logger: log);

        await foreach (ChatResponseUpdate _ in router.GetStreamingResponseAsync([User("read a.txt"), .. ToolRound("c1")])) { }
        Assert.Empty(log.Warnings);

        await foreach (ChatResponseUpdate _ in router.GetStreamingResponseAsync(ToolRound("c1"))) { }
        Assert.Contains("history was lost", Assert.Single(log.Warnings));
    }

    [Fact]
    public async Task The_routing_model_reads_only_the_end_of_a_long_conversation()
    {
        await AskAsync([.. Enumerable.Range(1, 41).Select(turn => new ChatMessage(turn % 2 == 1 ? ChatRole.User : ChatRole.Assistant, $"turn {turn}"))]);

        ChatMessage[] shown = Assert.Single(_hub.Asked);
        Assert.InRange(shown.Length, 1, 10);
        Assert.Equal("turn 41", shown[^1].Text);
    }
}
