using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace AgentFleet.Tests;

// The router swaps in the short step text only when the instructions it receives start with the chat agent's text. These tests
// build the agent the way the host does and send the request through the router, so a change in how the framework composes the
// instructions (or in the chat text) that would silently turn the swap off fails here.
public sealed class StepWorkerInstructionsPipelineTests : ContextTestBase
{
    private sealed class Recorder : ChatClientStub
    {
        public List<string?> Instructions { get; } = [];

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Instructions.Add(options?.Instructions);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")));
        }

        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (ChatResponseUpdate update in response.ToChatResponseUpdates()) yield return update;
        }
    }

    private const string StepOnlyPhrase = "You carry out one step of an approved plan";

    private (AIAgent Agent, Recorder Model) BuildAgent()
    {
        var model = new Recorder();
        (FleetRoutingChatClient router, _) = RouterRig.Build(Root, "step-instructions.config.json", [model], mode: null, Journal);
        AIFunction readFile = AIFunctionFactory.Create((string path) => $"contents of {path}", "read_file");
        AIFunction editFile = AIFunctionFactory.Create((string path) => $"edited {path}", "edit_file");
        AIAgent agent = FleetHarness.BuildAgent(router, AgentInstructions.Build(), [readFile, editFile], [new MachinePathContextProvider()]);
        return (agent, model);
    }

    private static string Normalize(string? text) => (text ?? string.Empty).Replace("\r\n", "\n");

    [Fact]
    public async Task A_plan_step_request_reaches_the_model_with_the_short_step_text_and_the_path_paragraph()
    {
        (AIAgent agent, Recorder model) = BuildAgent();
        AgentSession session = await agent.CreateSessionAsync();
        var options = new ChatClientAgentRunOptions(new ChatOptions
        {
            AdditionalProperties = new() { [FleetRoutingChatClient.RunnerTierKey] = FleetTiers.Standard }
        });

        await agent.RunAsync("do the step", session, options);

        string sent = Normalize(Assert.Single(model.Instructions));
        Assert.Contains(StepOnlyPhrase, sent, StringComparison.Ordinal);
        Assert.DoesNotContain(Normalize(AgentInstructions.Build()), sent, StringComparison.Ordinal);
        Assert.EndsWith(Normalize(HubPlatform.PathInstructions), sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_chat_request_reaches_the_model_with_the_full_chat_text_and_the_path_paragraph()
    {
        (AIAgent agent, Recorder model) = BuildAgent();
        AgentSession session = await agent.CreateSessionAsync();

        await agent.RunAsync("hello", session);

        string sent = Normalize(Assert.Single(model.Instructions));
        Assert.StartsWith(Normalize(AgentInstructions.Build()), sent, StringComparison.Ordinal);
        Assert.DoesNotContain(StepOnlyPhrase, sent, StringComparison.Ordinal);
        Assert.EndsWith(Normalize(HubPlatform.PathInstructions), sent, StringComparison.Ordinal);
    }
}
