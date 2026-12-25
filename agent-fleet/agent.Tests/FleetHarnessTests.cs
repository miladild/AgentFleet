using System.Reflection;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// Tests for the agent pipeline composition in FleetHarness.
/// </summary>
public sealed partial class FleetHarnessTests : ContextTestBase
{
    private sealed class RecordingChatClient : ChatClientStub
    {
        public ChatOptions? LastOptions { get; private set; }
        public int Requests { get; private set; }
        public IReadOnlyList<ChatMessage>? LastMessages { get; private set; }

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests++;
            LastOptions = options;
            LastMessages = messages.ToArray();
            ChatMessage reply = new ChatMessage(ChatRole.Assistant, "done");
            return Task.FromResult(new ChatResponse(reply));
        }
    }

    private FleetToolRegistry CreateRegistry()
    {
        string dir = Path.Combine(Root, "harness-registry");
        Directory.CreateDirectory(dir);
        var config = TestFleetConfig.Open(Path.Combine(dir, "fleet.config.json"));
        var readOnly = new SwappableNameSet(["read_file", "project_overview"]);
        return new FleetToolRegistry(config, ["read_file", "run_command", "write_file", "project_overview"], readOnly, NullLoggerFactory.Instance);
    }

    private FleetPlanModeService PlanMode(bool on)
    {
        string configPath = Path.Combine(Root, $"fleet-{Guid.NewGuid():N}.json");
        File.WriteAllText(configPath, $$"""
            { "triageModel": "t", "mode": "conservative", "planModeEnabled": {{(on ? "true" : "false")}},
              "nodes": [{ "name": "hub", "url": "http://127.0.0.1:11434/v1", "model": "m", "purpose": "", "fallback": true }], "tools": {} }
            """);
        var configStore = TestFleetConfig.Open(configPath);
        return new FleetPlanModeService(configStore, RequestContext);
    }

    private FleetFunctionInvoker NewInvoker(bool planMode = false, int rounds = 25)
    {
        string plansDir = Path.Combine(Root, "harness-plans-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(plansDir);
        var plans = TestPlanStores.Open(plansDir);
        Func<string, string?, CancellationToken, Task<string>> checkCommand = (command, _, _) =>
            Task.FromResult("Exit code: 0\n--- stdout ---\nok");
        var tools = new PlanTools(plans, TestDoubles.Valid, checkCommand);
        return new FleetFunctionInvoker(Journal, NullLogger.Instance, new FleetPlanCallPolicy(PlanMode(planMode), plans, new SwappableNameSet(PlanGate.BuiltInReadOnlyTools), tools, rounds));
    }

    [Fact]
    public void The_chain_from_outermost_to_innermost_is_ended_turn_dynamic_tools_function_invocation_then_the_model()
    {
        var fake = new RecordingChatClient();
        var registry = CreateRegistry();
        var invoker = NewInvoker();

        IChatClient client = FleetHarness.BuildAgentClient(fake, new FleetAgentServices(registry, Journal, PlanMode(false), invoker), NullLoggerFactory.Instance);

        var types = new List<string>();
        object? current = client;
        types.Add(current.GetType().Name);
        while (current is DelegatingChatClient delegating)
        {
            PropertyInfo? innerProp = typeof(DelegatingChatClient).GetProperty("InnerClient", BindingFlags.Instance | BindingFlags.NonPublic);
            current = innerProp?.GetValue(delegating);
            if (current is not null)
            {
                types.Add(current.GetType().Name);
            }
        }

        // The actual order from the built client is: EndedTurnChatClient -> DynamicToolsChatClient -> FunctionInvokingChatClient -> fleetClient
        // (The ChatClientBuilder applies .Use() in reverse order: last added is innermost)
        Assert.Equal(["EndedTurnChatClient", "DynamicToolsChatClient", "FunctionInvokingChatClient", "RecordingChatClient"], types);
    }

    [Fact]
    public void The_recovery_note_layer_is_added_only_when_the_setting_is_on()
    {
        var fake = new RecordingChatClient();
        IChatClient client = FleetHarness.BuildAgentClient(fake, new FleetAgentServices(CreateRegistry(), Journal, PlanMode(false), NewInvoker()), NullLoggerFactory.Instance, recoveryNoteEnabled: true);

        Assert.Equal(["EndedTurnChatClient", "ChatRecoveryNoteClient", "DynamicToolsChatClient", "FunctionInvokingChatClient", "RecordingChatClient"], ChainTypes(client));
    }

    [Fact]
    public async Task A_plan_runner_request_never_gets_the_recovery_note_through_the_real_chain()
    {
        var fake = new RecordingChatClient();
        IChatClient client = FleetHarness.BuildAgentClient(fake, new FleetAgentServices(CreateRegistry(), Journal, PlanMode(false), NewInvoker()), NullLoggerFactory.Instance, recoveryNoteEnabled: true);
        using (Scope(NewContextId()))
        {
            Journal.RecordToolExecution("lost-call", "read_file", "{\"path\":\"a.txt\"}", "file text", false);
            ChatMessage[] transcript = [new ChatMessage(ChatRole.User, "continue")];

            await client.GetResponseAsync(transcript);
            Assert.Contains(fake.LastMessages!, message => message.Text?.Contains("already ran earlier", StringComparison.Ordinal) == true);

            var runner = new ChatOptions { AdditionalProperties = new AdditionalPropertiesDictionary { [FleetRoutingChatClient.RunnerTierKey] = "heavy" } };
            await client.GetResponseAsync(transcript, runner);
            Assert.DoesNotContain(fake.LastMessages!, message => message.Text?.Contains("already ran earlier", StringComparison.Ordinal) == true);
        }
    }

    private static List<string> ChainTypes(IChatClient client)
    {
        var types = new List<string> { client.GetType().Name };
        object? current = client;
        while (current is DelegatingChatClient delegating)
        {
            PropertyInfo? innerProp = typeof(DelegatingChatClient).GetProperty("InnerClient", BindingFlags.Instance | BindingFlags.NonPublic);
            current = innerProp?.GetValue(delegating);
            if (current is not null)
            {
                types.Add(current.GetType().Name);
            }
        }

        return types;
    }

    [Fact]
    public void The_function_invocation_settings_are_the_measured_ones()
    {
        var fake = new RecordingChatClient();
        var registry = CreateRegistry();
        var invoker = NewInvoker();

        IChatClient client = FleetHarness.BuildAgentClient(fake, new FleetAgentServices(registry, Journal, PlanMode(false), invoker), NullLoggerFactory.Instance);

        var invocationClient = client.GetService(typeof(FunctionInvokingChatClient)) as FunctionInvokingChatClient;
        Assert.NotNull(invocationClient);
        Assert.True(invocationClient.IncludeDetailedErrors);
        Assert.Equal(200, invocationClient.MaximumIterationsPerRequest);
        Assert.Equal(6, invocationClient.MaximumConsecutiveErrorsPerRequest);
        Assert.NotNull(invocationClient.FunctionInvoker);
    }

    [Fact]
    public void Context_fitting_is_not_done_upstream_of_the_node_client()
    {
        var fake = new RecordingChatClient();
        var registry = CreateRegistry();
        var invoker = NewInvoker();

        IChatClient client = FleetHarness.BuildAgentClient(fake, new FleetAgentServices(registry, Journal, PlanMode(false), invoker), NullLoggerFactory.Instance);

        var types = new List<string>();
        object? current = client;
        while (current is DelegatingChatClient delegating)
        {
            types.Add(current.GetType().Name);
            PropertyInfo? innerProp = typeof(DelegatingChatClient).GetProperty("InnerClient", BindingFlags.Instance | BindingFlags.NonPublic);
            current = innerProp?.GetValue(delegating);
        }
        if (current is not null)
        {
            types.Add(current.GetType().Name);
        }

        // Rule 1: context fitting happens in the node client, not in the pipeline
        Assert.DoesNotContain(types, t => t.Contains("Compaction") || t.Contains("AIContextProvider"));
    }

    [Fact]
    public async Task Only_the_tools_the_registry_offers_reach_the_model()
    {
        var fake = new RecordingChatClient();

        // Create a registry and disable run_command
        string dir = Path.Combine(Root, "harness-registry-4");
        Directory.CreateDirectory(dir);
        var config = TestFleetConfig.Open(Path.Combine(dir, "fleet.config.json"));
        var readOnly = new SwappableNameSet(["read_file", "project_overview"]);
        var registry = new FleetToolRegistry(config, ["read_file", "run_command"], readOnly, NullLoggerFactory.Instance);

        // Disable run_command in the config
        config.Save(config.Current with
        {
            Tools = new Dictionary<string, FleetToolConfig>(config.Current.Tools) { ["run_command"] = new FleetToolConfig(false) }
        });

        var invoker = NewInvoker();

        IChatClient client = FleetHarness.BuildAgentClient(fake, new FleetAgentServices(registry, Journal, PlanMode(false), invoker), NullLoggerFactory.Instance);

        var tools = new AITool[]
        {
            AIFunctionFactory.Create(() => "ok", "read_file", "Reads a file."),
            AIFunctionFactory.Create(() => "ok", "run_command", "Runs a command.")
        };

        var options = new ChatOptions { Tools = tools.ToList() };
        await client.GetResponseAsync("test", options);

        // Precondition: the fake was called and received a tool list
        Assert.NotNull(fake.LastOptions);
        Assert.NotNull(fake.LastOptions.Tools);
        Assert.NotEmpty(fake.LastOptions.Tools);

        // Only read_file should reach the model (run_command is disabled in the registry)
        Assert.Single(fake.LastOptions.Tools, t => t.Name == "read_file");
        Assert.DoesNotContain(fake.LastOptions.Tools, t => t.Name == "run_command");
    }

    // Asks for one web search, then answers.
    private sealed class SearchingModel : ChatClientStub
    {
        public List<string[]> OfferedTools { get; } = [];
        public string? ToolResult { get; private set; }

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            ChatMessage[] list = messages.ToArray();
            OfferedTools.Add(options?.Tools?.Select(tool => tool.Name).ToArray() ?? []);
            if (list.SelectMany(message => message.Contents).OfType<FunctionResultContent>().FirstOrDefault() is { } result)
            {
                ToolResult = result.Result?.ToString();
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "done")));
            }

            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("w1", "web_search", new Dictionary<string, object?> { ["query"] = "node test server close" })])));
        }
    }

    [Fact]
    public async Task A_steps_model_is_not_offered_web_search_and_a_call_to_it_is_refused()
    {
        var model = new SearchingModel();
        string dir = Path.Combine(Root, "harness-registry-web");
        Directory.CreateDirectory(dir);
        var config = TestFleetConfig.Open(Path.Combine(dir, "fleet.config.json"));
        var registry = new FleetToolRegistry(config, ["read_file", "web_search"], new SwappableNameSet(["read_file"]), NullLoggerFactory.Instance);
        IChatClient client = FleetHarness.BuildAgentClient(model, new FleetAgentServices(registry, Journal, PlanMode(false), NewInvoker()), NullLoggerFactory.Instance);

        await client.GetResponseAsync("fix the step", new ChatOptions
        {
            Tools = [AIFunctionFactory.Create(() => "ok", "read_file"), AIFunctionFactory.Create((string query) => $"results for {query}", "web_search")],
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                [FleetRoutingChatClient.RunnerTierKey] = "standard",
                [StepToolActivity.Key] = new StepToolActivity()
            }
        });

        Assert.DoesNotContain("web_search", model.OfferedTools[0]);
        Assert.DoesNotContain("results for", model.ToolResult);
    }

    [Fact]
    public void The_web_tools_are_for_chat_only()
    {
        Assert.False(PlanRunnerToolPolicy.Offers("web_fetch", fromRunner: true, role: null));
        Assert.False(PlanRunnerToolPolicy.Offers("web_search", fromRunner: true, role: null, disputeOffered: true));
        Assert.False(PlanRunnerToolPolicy.Offers("web_search", fromRunner: true, role: PlanRunnerToolPolicy.TestWriterRole));
        Assert.True(PlanRunnerToolPolicy.Offers("web_search", fromRunner: false, role: null));
        Assert.True(PlanRunnerToolPolicy.Offers("web_fetch", fromRunner: false, role: null));
        Assert.NotNull(PlanRunnerToolPolicy.Refusal("web_search", role: null));
        Assert.NotNull(PlanRunnerToolPolicy.Refusal("web_fetch", role: PlanRunnerToolPolicy.StepReviewRole));
    }
}
