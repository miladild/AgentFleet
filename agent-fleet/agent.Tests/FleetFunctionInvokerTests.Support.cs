using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class FleetFunctionInvokerTests
{
    private readonly string _plansDir = ScratchPaths.Unique("fleet-invoker-plans-");

    private static readonly TimeSpan SafetyLimit = ChatApprovalsTests.SafetyLimit;

    private FleetPlanModeService PlanMode(bool on)
    {
        string configPath = Path.Combine(Path.GetTempPath(), $"fleet-{Guid.NewGuid():N}.json");
        File.WriteAllText(configPath, $$"""
            { "triageModel": "t", "mode": "conservative", "planModeEnabled": {{(on ? "true" : "false")}},
              "nodes": [{ "name": "hub", "url": "http://127.0.0.1:11434/v1", "model": "m", "purpose": "", "fallback": true }], "tools": {} }
            """);
        var configStore = new FleetConfigStore(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["FLEET_CONFIG_PATH"] = configPath }).Build());
        return new FleetPlanModeService(configStore, RequestContext);
    }

    private FleetFunctionInvoker NewInvoker(bool planMode = false, int rounds = 25, ChatApprovals? approvals = null, string approvalLevel = "off", IReadOnlySet<string>? readOnly = null)
    {
        Directory.CreateDirectory(_plansDir);
        var plans = TestPlanStores.Open(_plansDir);
        var validator = new FakeValidator(code => new DiagramCheck(true, true, code, null));
        Func<string, string?, CancellationToken, Task<string>> checkCommand = (command, _, _) =>
            Task.FromResult("Exit code: 0\n--- stdout ---\nok");
        var tools = new PlanTools(plans, validator, checkCommand);
        return new FleetFunctionInvoker(Journal, NullLogger.Instance, new FleetPlanCallPolicy(PlanMode(planMode), plans, new SwappableNameSet(readOnly ?? PlanGate.BuiltInReadOnlyTools), tools, rounds),
            approvals is null ? null : new ChatApprovalPolicy(approvals, () => approvalLevel));
    }

    private sealed class ScriptedModel(Func<int, FunctionCallContent?> call) : IChatClient
    {
        public int Requests { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Requests++;
            FunctionCallContent? next = call(Requests - 1);
            ChatMessage reply = next is null
                ? new ChatMessage(ChatRole.Assistant, "done")
                : new ChatMessage(ChatRole.Assistant, [next]);
            return Task.FromResult(new ChatResponse(reply));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private async Task<string[]> RunAsync(FleetFunctionInvoker invoker, ScriptedModel model, AITool tool, bool runner, string? role = null, string? contextId = null, CancellationToken cancellationToken = default, StepToolActivity? activity = null)
    {
        IChatClient client = new ChatClientBuilder(model).UseFunctionInvocation(null, o =>
        {
            o.IncludeDetailedErrors = true;
            o.MaximumIterationsPerRequest = 200;
            o.MaximumConsecutiveErrorsPerRequest = 6;
            o.FunctionInvoker = invoker.InvokeAsync;
        }).Build();

        var options = new ChatOptions { Tools = [tool] };
        if (runner)
        {
            options.AdditionalProperties = new AdditionalPropertiesDictionary { [FleetRoutingChatClient.RunnerTierKey] = "standard" };
            if (role is not null)
                options.AdditionalProperties[FleetRoutingChatClient.RunnerRoleKey] = role;
            if (activity is not null)
                options.AdditionalProperties[StepToolActivity.Key] = activity;
        }

        using IDisposable scope = Scope(contextId ?? NewContextId());
        ChatResponse response = await client.GetResponseAsync("go", options, cancellationToken);
        return response.Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .Select(c => c.Result?.ToString() ?? "").ToArray();
    }

    private static ChatApprovals NewApprovals(ManualClock? clock = null) =>
        new(clock ?? new ManualClock(), () => 240, NullLogger.Instance);

    private static ScriptedModel OneWriteCall(string toolName) =>
        new(round => round == 0
            ? new FunctionCallContent("c" + round, toolName, new Dictionary<string, object?> { ["path"] = "f", ["content"] = "x" })
            : null);

    private static ScriptedModel CallOnce(string toolName, Dictionary<string, object?> arguments) =>
        new(round => round == 0 ? new FunctionCallContent("c" + round, toolName, arguments) : null);
}
