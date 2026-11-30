using Microsoft.Extensions.AI;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed class FleetStepSessionTests
{
    private sealed class ScriptedChatClient(Func<int, Exception?> failure, Func<int, string>? reply = null) : IChatClient
    {
        private int _calls;

        public List<ChatMessage[]> Requests { get; } = [];

        public List<ChatOptions?> Options { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            int call = ++_calls;
            Requests.Add(messages.ToArray());
            Options.Add(options);
            if (failure(call) is { } exception)
            {
                throw exception;
            }

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply?.Invoke(call) ?? $"answer {call}")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static FleetStepAgent Agent(ScriptedChatClient client) =>
        new(new ChatClientAgent(client, instructions: "You are a test model.", name: "test"));

    private static string TextOf(ChatMessage message) => message.Text ?? string.Empty;

    [Fact]
    public async Task A_second_message_reaches_the_model_with_the_first_exchange_before_it_and_the_machine_it_names()
    {
        var client = new ScriptedChatClient(_ => null);
        // A role session: this test is about what the conversation holds, and a step's session would also be nudged when the
        // scripted answer calls no tool.
        IStepSession session = Agent(client).OpenSession("probe");

        Assert.False(session.HasHistory);
        await session.SendAsync("the whole task", "standard", "worker-a", default);
        Assert.True(session.HasHistory);
        await session.SendAsync("the check failed", "standard", "hub", default);

        Assert.Equal(2, client.Requests.Count);
        string[] second = client.Requests[1].Select(TextOf).ToArray();
        Assert.Contains("the whole task", second);
        Assert.Contains("answer 1", second);
        Assert.Contains("the check failed", second);
        Assert.Equal("worker-a", client.Options[0]!.AdditionalProperties![FleetRoutingChatClient.RunnerMachineKey]);
        Assert.Equal("hub", client.Options[1]!.AdditionalProperties![FleetRoutingChatClient.RunnerMachineKey]);
        Assert.Equal("standard", client.Options[1]!.AdditionalProperties![FleetRoutingChatClient.RunnerTierKey]);
    }

    [Fact]
    public async Task A_message_that_failed_left_nothing_in_the_conversation_so_the_next_one_has_to_be_the_whole_task()
    {
        var client = new ScriptedChatClient(call => call == 1 ? new HttpRequestException("the worker went away") : null);
        IStepSession session = Agent(client).OpenSession();

        await Assert.ThrowsAsync<HttpRequestException>(() => session.SendAsync("the whole task", "standard", "worker-a", default));
        Assert.False(session.HasHistory);
        await session.SendAsync("the whole task again", "standard", "worker-a", default);

        string[] retried = client.Requests[1].Select(TextOf).ToArray();
        Assert.Contains("the whole task again", retried);
        Assert.DoesNotContain("the whole task", retried);
        Assert.True(session.HasHistory);
    }

    [Fact]
    public async Task A_conversation_with_a_role_carries_it_to_the_router_and_is_not_nudged_to_make_a_change()
    {
        var client = new ScriptedChatClient(_ => null, _ => string.Empty);
        IStepSession session = Agent(client).OpenSession(PlanRunnerToolPolicy.CheckAuditRole);

        StepAgentReply reply = await session.SendAsync("audit this check", "heavy", "hub", default);

        // An answer in words, or none, is a valid audit: there is nothing to finish, so nothing asks for a change.
        Assert.Single(client.Requests);
        Assert.Equal(string.Empty, reply.Text);
        Assert.Equal(PlanRunnerToolPolicy.CheckAuditRole, client.Options[0]!.AdditionalProperties![FleetRoutingChatClient.RunnerRoleKey]);
        Assert.Equal("heavy", client.Options[0]!.AdditionalProperties![FleetRoutingChatClient.RunnerTierKey]);
        Assert.Equal("hub", client.Options[0]!.AdditionalProperties![FleetRoutingChatClient.RunnerMachineKey]);

        // A conversation that carries out a step has no role.
        var stepClient = new ScriptedChatClient(_ => null);
        await Agent(stepClient).OpenSession().SendAsync("the whole task", "standard", null, default);
        Assert.False(stepClient.Options[0]!.AdditionalProperties!.ContainsKey(FleetRoutingChatClient.RunnerRoleKey));
    }

    [Fact]
    public async Task The_tool_calls_of_a_turn_come_back_with_their_arguments_as_text()
    {
        var client = new CallingChatClient(
            new FunctionCallContent("c1", "propose_check", new Dictionary<string, object?> { ["check"] = "npm run build", ["why"] = "dev never exits" }),
            new FunctionCallContent("c2", "report_blocker", new Dictionary<string, object?>
            {
                ["kind"] = System.Text.Json.JsonDocument.Parse("\"environment\"").RootElement,
                ["evidence"] = System.Text.Json.JsonDocument.Parse("{\"a\":1}").RootElement
            }),
            new FunctionCallContent("c3", "edit_file", null));
        IStepSession session = new FleetStepAgent(new ChatClientAgent(client, instructions: "test", name: "test")).OpenSession();

        StepAgentReply reply = await session.SendAsync("the whole task", "standard", null, default);

        Assert.Equal(3, reply.ToolCalls);
        Assert.NotNull(reply.Calls);
        Assert.Equal(["propose_check", "report_blocker", "edit_file"], reply.Calls.Select(call => call.Name));
        Assert.Equal("npm run build", reply.Calls[0].Arguments["check"]);
        Assert.Equal("environment", reply.Calls[1].Arguments["kind"]);
        Assert.Equal("{\"a\":1}", reply.Calls[1].Arguments["evidence"]);
        Assert.Empty(reply.Calls[2].Arguments);
        Assert.Equal("npm run build", CheckAudit.ProposalFrom(reply)!.Value.Check);
        Assert.Equal("environment", CheckAudit.BlockerFrom(reply)!.Kind);
    }

    private sealed class CallingChatClient(params AIContent[] contents) : IChatClient
    {
        private int _sent;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            // The tools are not registered with the agent, so the invocation loop asks once more; a model answers in words then.
            Task.FromResult(new ChatResponse(_sent++ == 0 ? new ChatMessage(ChatRole.Assistant, [.. contents]) : new ChatMessage(ChatRole.Assistant, "done")));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task An_empty_reply_is_nudged_once_inside_the_same_conversation()
    {
        var client = new ScriptedChatClient(_ => null, call => call == 1 ? string.Empty : "done");
        IStepSession session = Agent(client).OpenSession();

        StepAgentReply reply = await session.SendAsync("the whole task", "standard", null, default);

        Assert.Equal(2, client.Requests.Count);
        Assert.Contains(FleetStepAgent.Nudge, client.Requests[1].Select(TextOf));
        Assert.Contains("the whole task", client.Requests[1].Select(TextOf));
        Assert.Equal("done", reply.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(PlanRunnerToolPolicy.StepReviewRole)]
    [InlineData(PlanRunnerToolPolicy.CheckAuditRole)]
    public async Task A_message_that_set_no_answer_cap_is_sent_without_one(string? role)
    {
        var client = new ScriptedChatClient(_ => null);
        IStepSession session = Agent(client).OpenSession(role);

        await session.SendAsync("the whole task", "standard", "hub", default);

        Assert.NotEmpty(client.Options);
        Assert.All(client.Options, options => Assert.Null(options!.MaxOutputTokens));
    }

    [Fact]
    public async Task An_answer_cap_reaches_the_model_on_the_message_it_was_set_for_and_no_later_one()
    {
        var client = new ScriptedChatClient(_ => null);
        IStepSession session = Agent(client).OpenSession(PlanRunnerToolPolicy.TestRulingRole);

        session.CapAnswer(1200);
        await session.SendAsync("the whole task", "standard", "hub", default);
        session.CapAnswer(300);
        await session.SendAsync("the verdict alone", "standard", "hub", default);
        await session.SendAsync("one more message", "standard", "hub", default);

        Assert.Equal(3, client.Options.Count);
        Assert.Equal(1200, client.Options[0]!.MaxOutputTokens);
        Assert.Equal(300, client.Options[1]!.MaxOutputTokens);
        Assert.Null(client.Options[2]!.MaxOutputTokens);
    }
}
