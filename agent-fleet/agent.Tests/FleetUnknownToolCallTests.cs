using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

/// <summary>
/// Calls to tools that a request does not offer, through the agent chain the project builds (FleetHarness.BuildAgentClient).
/// </summary>
public sealed class FleetUnknownToolCallTests : ContextTestBase
{
    /// <summary>A model whose answer for each call number comes from a script, and that records every request it receives.</summary>
    private sealed class ScriptedChatClient(Func<int, ChatResponse> reply) : IChatClient
    {
        public int Calls { get; private set; }
        public List<List<ChatMessage>> Requests { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Requests.Add(messages.ToList());
            return Task.FromResult(reply(Calls));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private static ChatResponse CallTool(string name) =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call-" + name, name, new Dictionary<string, object?> { ["path"] = "a.txt" })]));

    private static ChatResponse Text(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    private static bool HasNote(IEnumerable<ChatMessage> messages) =>
        messages.Any(message => message.Contents.OfType<TextContent>().Any(text => text.Text.StartsWith("Fleet note:", StringComparison.Ordinal)));

    private static ChatOptions RunnerRuling(params AITool[] tools) => new()
    {
        Tools = tools,
        AdditionalProperties = new AdditionalPropertiesDictionary
        {
            [FleetRoutingChatClient.RunnerTierKey] = "heavy",
            [FleetRoutingChatClient.RunnerRoleKey] = PlanRunnerToolPolicy.TestRulingRole,
        },
    };

    private FleetPlanModeService PlanMode()
    {
        string configPath = Path.Combine(Path.GetTempPath(), $"fleet-{Guid.NewGuid():N}.json");
        File.WriteAllText(configPath, """
            { "triageModel": "t", "mode": "conservative", "planModeEnabled": false,
              "nodes": [{ "name": "hub", "url": "http://127.0.0.1:11434/v1", "model": "m", "purpose": "", "fallback": true }], "tools": {} }
            """);
        var configStore = new FleetConfigStore(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = configPath }).Build());
        return new FleetPlanModeService(configStore, RequestContext);
    }

    private static FleetToolRegistry CreateRegistry()
    {
        string dir = Path.Combine(Path.GetTempPath(), "fleet-unknown-registry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var config = new FleetConfigStore(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = Path.Combine(dir, "fleet.config.json") })
            .Build());
        var readOnly = new SwappableNameSet(["read_file", "project_overview"]);
        return new FleetToolRegistry(config, ["read_file", "run_command", "write_file", "project_overview"], readOnly, NullLoggerFactory.Instance);
    }

    private IChatClient Chain(IChatClient model)
    {
        string plansDir = Path.Combine(Path.GetTempPath(), "fleet-unknown-plans-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(plansDir);
        var plans = new FleetPlanStore(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["FLEET_PLANS_DIR"] = plansDir }).Build());
        var validator = new FakeValidator(code => new DiagramCheck(true, true, code, null));
        Func<string, string?, CancellationToken, Task<string>> checkCommand = (command, _, _) =>
            Task.FromResult("Exit code: 0\n--- stdout ---\nok");
        var tools = new PlanTools(plans, validator, checkCommand);
        var invoker = new FleetFunctionInvoker(Journal, PlanMode(), plans, new SwappableNameSet(PlanGate.BuiltInReadOnlyTools), tools, NullLogger.Instance, 25);
        return FleetHarness.BuildAgentClient(model, CreateRegistry(), Journal, PlanMode(), invoker, NullLoggerFactory.Instance);
    }

    [Fact]
    public async Task A_ruling_that_keeps_calling_a_tool_it_was_not_offered_ends_after_one_note()
    {
        var model = new ScriptedChatClient(_ => CallTool("edit_file"));
        IChatClient client = Chain(model);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "rule on the test")],
            RunnerRuling(AIFunctionFactory.Create(() => "ok", "read_file", "Reads a file.")));

        // The response of a turn carries the messages of the whole turn: the last one is where the turn ended.
        Assert.Equal(2, model.Calls);
        ChatMessage last = response.Messages.Last();
        Assert.DoesNotContain(last.Contents, content => content is FunctionCallContent);
        Assert.StartsWith("Fleet note:", last.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_note_to_a_ruling_lists_the_tools_the_request_has()
    {
        var model = new ScriptedChatClient(call => call == 1 ? CallTool("edit_file") : Text("done"));
        IChatClient client = Chain(model);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "rule on the test")],
            RunnerRuling(AIFunctionFactory.Create(() => "ok", "read_file", "Reads a file.")));

        Assert.Equal(2, model.Calls);
        Assert.True(HasNote(model.Requests[1]));
        Assert.Contains(model.Requests[1].SelectMany(message => message.Contents.OfType<TextContent>()), text => text.Text.Contains("read_file", StringComparison.Ordinal));
        Assert.Equal("done", response.Messages.Last().Text);
    }

    // The ruling is read line by line, so a note in the model's answer must not share a line with the model's own words.
    [Fact]
    public async Task A_verdict_in_the_same_answer_as_an_unoffered_call_can_still_be_read()
    {
        var model = new ScriptedChatClient(call => call == 1
            ? new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new TextContent("VERDICT: CODE-WRONG\nThe code returns the wrong value."),
                 new FunctionCallContent("call-1", "edit_file", new Dictionary<string, object?> { ["path"] = "a.txt" })]))
            : Text("Nothing more to add."));
        IChatClient client = Chain(model);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "rule on the test")],
            RunnerRuling(AIFunctionFactory.Create(() => "ok", "read_file", "Reads a file.")));

        Assert.Equal(TestRulingKind.CodeWrong, TestRuling.Parse(response.Text).Kind);
    }

    [Fact]
    public async Task A_normal_tool_call_in_a_ruling_is_unchanged()
    {
        var model = new ScriptedChatClient(call => call == 1 ? CallTool("read_file") : Text("done"));
        IChatClient client = Chain(model);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "rule on the test")],
            RunnerRuling(AIFunctionFactory.Create(() => "ok", "read_file", "Reads a file.")));

        Assert.Equal(2, model.Calls);
        Assert.False(HasNote(model.Requests[1]));
        Assert.Equal("done", response.Text);
    }

    [Fact]
    public async Task A_chat_request_that_calls_an_unknown_tool_gets_no_note()
    {
        var model = new ScriptedChatClient(call => call == 1 ? CallTool("edit_file") : Text("done"));
        IChatClient client = Chain(model);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "make the change")],
            new ChatOptions { Tools = [AIFunctionFactory.Create(() => "ok", "read_file", "Reads a file.")] });

        Assert.Equal(2, model.Calls);
        Assert.False(HasNote(model.Requests[1]));
        Assert.Equal("done", response.Text);
    }

    [Fact]
    public async Task A_client_declared_tool_still_comes_back_to_the_chat_client_unchanged()
    {
        var declaration = AIFunctionFactory.CreateDeclaration("client_tool", "A tool the client runs.",
            JsonDocument.Parse("""{"type":"object","properties":{}}""").RootElement);
        var model = new ScriptedChatClient(_ => CallTool("client_tool"));
        IChatClient client = Chain(model);

        ChatResponse response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "use the client tool")],
            new ChatOptions { Tools = [declaration] });

        Assert.Equal(1, model.Calls);
        FunctionCallContent call = Assert.Single(response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>());
        Assert.Equal("client_tool", call.Name);
    }
}
