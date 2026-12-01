using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed class WorkerPlatformPipelineTests
{
    [Theory]
    [InlineData("linux", false)]
    [InlineData("windows", false)]
    [InlineData("linux", true)]
    [InlineData("windows", true)]
    public async Task The_agent_sends_worker_instructions_inside_the_scope_and_hub_instructions_afterwards(string platform, bool streaming)
    {
        var recorder = new RecordingClient();
        using IChatClient pipeline = new ChatClientBuilder(recorder).UseFunctionInvocation().Build();
        AIAgent agent = new ChatClientAgent(pipeline, new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = "You are a local coding assistant." },
            AIContextProviders = [new MachinePathContextProvider()]
        });
        var config = new FleetWorkerWorkspaceConfig("worker.example.test", "fleet-test", "C:/fleet-test/key", "SHA256:test",
            platform == "linux" ? "/fleet-test/workspace" : "C:/fleet-test/workspace", platform);
        using var worker = new WorkerWorkspaceSession(new WorkerSessionSetup("worker-test", config, "C:/fleet-test/project", TimeSpan.FromSeconds(1)), NullLogger.Instance);
        var runOptions = new ChatClientAgentRunOptions(new ChatOptions
        {
            AdditionalProperties = new() { [FleetRoutingChatClient.RunnerTierKey] = "light" }
        });

        Assert.Null(WorkerWorkspaceContext.Current);
        using (worker.Enter())
        {
            await Task.Yield();
            await RunAsync(agent, streaming, runOptions);

            RecordingClient.Request request = Assert.Single(recorder.Requests);
            Assert.Equal(platform, request.Platform);
            Assert.Contains("You are a local coding assistant.", request.Instructions);
            Assert.Contains(platform == "linux" ? "Linux worker" : "Windows worker", request.Instructions);
            Assert.DoesNotContain(HubPlatform.PathInstructions, request.Instructions);
            Assert.Contains("Use project-relative paths", request.Instructions);
            Assert.Equal("light", request.Tier);
        }

        Assert.Null(WorkerWorkspaceContext.Current);
        await RunAsync(agent, streaming, null);

        Assert.Equal(2, recorder.Requests.Count);
        Assert.Null(recorder.Requests[1].Platform);
        Assert.Contains(HubPlatform.PathInstructions, recorder.Requests[1].Instructions);
        Assert.DoesNotContain("During this plan step", recorder.Requests[1].Instructions);
    }

    [Fact]
    public void Each_machine_gets_its_own_paragraph()
    {
        Assert.Equal(HubPlatform.PathInstructions, MachinePathContextProvider.Paragraph(null));
        Assert.Contains("Linux worker", MachinePathContextProvider.Paragraph("linux"));
        Assert.Contains("/dev/null", MachinePathContextProvider.Paragraph("linux"));
        Assert.Contains("Windows worker", MachinePathContextProvider.Paragraph("Windows"));
        Assert.Contains("PowerShell 5.1", MachinePathContextProvider.Paragraph("windows"));
    }

    private static async Task RunAsync(AIAgent agent, bool streaming, ChatClientAgentRunOptions? options)
    {
        AgentSession session = await agent.CreateSessionAsync();
        if (streaming)
        {
            await foreach (AgentResponseUpdate _ in agent.RunStreamingAsync("Inspect the project.", session, options))
            {
            }
        }
        else
        {
            await agent.RunAsync("Inspect the project.", session, options);
        }
    }

    private sealed class RecordingClient : IChatClient
    {
        internal sealed record Request(string Instructions, string? Platform, string? Tier);
        public List<Request> Requests { get; } = [];

        private void Record(IEnumerable<ChatMessage> messages, ChatOptions? options) => Requests.Add(new Request(
            string.Join('\n', messages.Where(message => message.Role == ChatRole.System).Select(message => message.Text)) + "\n" + options?.Instructions,
            WorkerWorkspaceContext.Current?.Platform,
            options?.AdditionalProperties?.TryGetValue(FleetRoutingChatClient.RunnerTierKey, out object? tier) == true ? tier?.ToString() : null));

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Record(messages, options);
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, "Done."));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Record(messages, options);
            yield return new ChatResponseUpdate(ChatRole.Assistant, "Done.");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
