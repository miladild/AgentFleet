using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

// The model must see the whole conversation on every request. A streamed answer with a tool call once broke that: the framework marks
// the streamed updates with a conversation id of its own, the tool loop took the marked updates as a sign that the model's service keeps
// the conversation, and sent only the tool's result. The agent then gave up its own history for good, so the steps of every later plan
// lost theirs as well, because chats and plans share one agent.
public sealed class HarnessAgentHistoryTests
{
    // Answers its first request with a tool call and every later one with a word, and keeps the roles of the messages it was sent.
    private sealed class Model : ChatClientStub
    {
        public List<string> Roles { get; } = [];

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Roles.Add(string.Join(' ', messages.Select(message => message.Role.Value)));
            return Task.FromResult(Roles.Count == 1
                ? new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    [new FunctionCallContent("c1", "read_file", new Dictionary<string, object?> { ["path"] = "a.txt" })]))
                : new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")));
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (ChatResponseUpdate update in response.ToChatResponseUpdates()) yield return update;
        }
    }

    private static (AIAgent Agent, Model Model) Build()
    {
        var model = new Model();
        IChatClient agentClient = new ChatClientBuilder(model).UseFunctionInvocation().Build();
        AIFunction readFile = AIFunctionFactory.Create((string path) => $"contents of {path}", "read_file");
        return (FleetHarness.BuildAgent(agentClient, "instructions", [readFile], [new MachinePathContextProvider()]), model);
    }

    private static async Task AskAsync(AIAgent agent, AgentSession session, string message, bool streaming)
    {
        if (streaming)
        {
            await foreach (AgentResponseUpdate _ in agent.RunStreamingAsync(message, session)) { }
        }
        else
        {
            await agent.RunAsync(message, session);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_request_after_a_tool_call_and_the_next_question_carry_the_whole_conversation(bool streaming)
    {
        (AIAgent agent, Model model) = Build();
        AgentSession session = await agent.CreateSessionAsync();

        await AskAsync(agent, session, "what does the file say?", streaming);
        await AskAsync(agent, session, "and then?", streaming);

        Assert.Equal(["user", "user assistant tool", "user assistant tool assistant user"], model.Roles);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_plan_step_keeps_its_conversation_after_a_chat_that_used_a_tool(bool streaming)
    {
        (AIAgent agent, Model model) = Build();
        await AskAsync(agent, await agent.CreateSessionAsync(), "what does the file say?", streaming);
        int chat = model.Roles.Count;
        IStepSession step = new FleetStepAgent(agent).OpenSession(PlanRunnerToolPolicy.StepReviewRole);

        await step.SendAsync("review the step", "standard", null, CancellationToken.None);
        await step.SendAsync("list what is missing", "standard", null, CancellationToken.None);

        Assert.Equal(["user", "user assistant user"], model.Roles.Skip(chat));
    }
}
