using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

/// <summary>Which machine takes a chat that has used tools: the hub while the tools of the latest question run, the routing model's pick for the next question.</summary>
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
    public async Task A_tool_round_in_progress_stays_on_the_hub_without_asking()
    {
        await AskAsync([User("read a.txt"), .. ToolRound("c1"), new(ChatRole.Assistant, "It holds a list."), User("and b.txt?"), .. ToolRound("c2")]);

        Assert.Empty(_hub.Asked);
        Assert.Equal(1, _hub.Answered);
        Assert.Empty(_worker.Calls);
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
