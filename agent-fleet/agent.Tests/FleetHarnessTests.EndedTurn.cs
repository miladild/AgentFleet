using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

// A call that ends the turn also ends it for the other calls of the same reply: the whole agent is run here, because the framework's
// agent has a function loop of its own around the fleet's.
public sealed partial class FleetHarnessTests
{
    private readonly List<string> _ran = [];

    // Makes the given calls in its first reply, and answers in words when it is asked again.
    private sealed class CallingModel(params FunctionCallContent[] calls) : ChatClientStub
    {
        public int Requests { get; private set; }

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(Requests++ == 0
                ? new ChatMessage(ChatRole.Assistant, [.. calls])
                : new ChatMessage(ChatRole.Assistant, "asked again")));

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (ChatResponseUpdate update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            {
                yield return update;
            }
        }
    }

    private static FunctionCallContent Call(string id, string tool, string argument, string value) => new(id, tool, new Dictionary<string, object?> { [argument] = value });

    private static ChatOptions RunnerRequest() => new()
    {
        AdditionalProperties = new AdditionalPropertiesDictionary
        {
            [FleetRoutingChatClient.RunnerTierKey] = "standard",
            [StepToolActivity.Key] = new StepToolActivity()
        }
    };

    // Runs one turn of the whole agent and returns the result of each call, by the call's id.
    private async Task<Dictionary<string, string?>> RunTurnAsync(CallingModel model, FleetFunctionInvoker invoker, ChatOptions options, bool streaming)
    {
        AITool Tool(string name, string answer) => AIFunctionFactory.Create((string? path = null, string? command = null, string? plan = null) =>
        {
            _ran.Add(name + " " + (path ?? command ?? plan));
            return answer;
        }, name);
        IChatClient client = FleetHarness.BuildAgentClient(model, new FleetAgentServices(CreateRegistry(), Journal, PlanMode(false), invoker), NullLoggerFactory.Instance);
        AIAgent agent = FleetHarness.BuildAgent(client, "rules",
            [Tool("read_file", "text"), Tool("write_file", "written"), Tool("run_command", "Exit code: 0"), Tool("propose_plan", "Plan saved. [plan:abc]")], []);
        AgentSession session = await agent.CreateSessionAsync();
        var run = new ChatClientAgentRunOptions(options);
        var contents = new List<AIContent>();
        if (streaming)
        {
            await foreach (AgentResponseUpdate update in agent.RunStreamingAsync("do it", session, run))
            {
                contents.AddRange(update.Contents);
            }
        }
        else
        {
            contents.AddRange((await agent.RunAsync("do it", session, run)).Messages.SelectMany(message => message.Contents));
        }

        return contents.OfType<FunctionResultContent>().ToDictionary(result => result.CallId, result => result.Result?.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_refused_call_that_ends_the_turn_keeps_the_replys_other_calls_from_running(bool streaming)
    {
        var model = new CallingModel(Call("c1", "run_command", "command", "git push"), Call("c2", "write_file", "path", "a.txt"), Call("c3", "no_such_tool", "path", "a.txt"));

        Dictionary<string, string?> results = await RunTurnAsync(model, NewInvoker(), RunnerRequest(), streaming);

        Assert.Empty(_ran);
        Assert.Equal(1, model.Requests);
        Assert.StartsWith("Blocked", results["c1"]);
        Assert.Equal(EndedTurnChatClient.NotRun, results["c2"]);
        Assert.Equal(EndedTurnChatClient.NotRun, results["c3"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_last_allowed_round_ends_with_the_call_that_reached_the_limit(bool streaming)
    {
        var model = new CallingModel(Call("c1", "read_file", "path", "a.txt"), Call("c2", "write_file", "path", "a.txt"));

        Dictionary<string, string?> results = await RunTurnAsync(model, NewInvoker(rounds: 1), RunnerRequest(), streaming);

        Assert.Equal(["read_file a.txt"], _ran);
        Assert.Equal(1, model.Requests);
        Assert.Equal(EndedTurnChatClient.NotRun, results["c2"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Of_two_plans_proposed_in_one_reply_the_first_stays(bool streaming)
    {
        var model = new CallingModel(Call("c1", "propose_plan", "plan", "first"), Call("c2", "propose_plan", "plan", "second"));

        Dictionary<string, string?> results = await RunTurnAsync(model, NewInvoker(), new ChatOptions(), streaming);

        Assert.Equal(["propose_plan first"], _ran);
        Assert.Equal(1, model.Requests);
        Assert.Equal(EndedTurnChatClient.NotRun, results["c2"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_call_of_a_tool_the_client_declared_is_left_for_the_client(bool streaming)
    {
        var model = new CallingModel(Call("c1", "read_file", "path", "a.txt"), Call("c2", "show_page", "path", "a.html"));
        AITool declared = AIFunctionFactory.CreateDeclaration("show_page", "Shows a page in the browser.", JsonDocument.Parse("""{"type":"object"}""").RootElement);

        Dictionary<string, string?> results = await RunTurnAsync(model, NewInvoker(), new ChatOptions { Tools = [declared] }, streaming);

        Assert.Empty(_ran);
        Assert.Equal(1, model.Requests);
        Assert.Equal(EndedTurnChatClient.NotRun, Assert.Contains("c1", results));
        Assert.DoesNotContain("c2", results);
    }
}
