using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace AgentFleet;

/// <summary>Runs one focused piece of work with a model of the requested tier.</summary>
internal interface IStepAgent
{
    Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken cancellationToken);

    Task<StepAgentReply> RunStepAsync(string prompt, string tier, string? machine, CancellationToken cancellationToken) =>
        RunStepAsync(prompt, tier, cancellationToken);

    /// <summary>
    /// A conversation with a model that the runner keeps sending messages into: the check output of a failed round goes
    /// back into the same conversation, so the model still has the task and everything it did.
    /// </summary>
    IStepSession OpenSession();

    /// <summary>
    /// A conversation for one job that is not carrying out a step: <see cref="PlanRunnerToolPolicy.CheckAuditRole"/> is
    /// a model asked whether a step's check is broken, with read-only tools and propose_check and nothing else. Doubles
    /// without a notion of roles open an ordinary conversation.
    /// </summary>
    IStepSession OpenSession(string? role) => OpenSession();
}

/// <summary>
/// One conversation. The tier and machine are given per message, so a conversation can continue on another machine
/// (measured: the history, tool calls included, is understood by the second model, in both directions).
/// </summary>
internal interface IStepSession
{
    /// <summary>
    /// True once a message has been answered. A message that failed or timed out left nothing in the conversation, so
    /// until then the next message has to be the whole task, not a follow-up.
    /// </summary>
    bool HasHistory { get; }

    void ConfigurePrompt(PlanStepPromptData? data) { }

    /// <summary>Whether the next message may offer dispute_test (an ordinary step while frozen tests are in play). Off by default.</summary>
    void OfferDispute(bool offered) { }

    /// <summary>Whether the next message may offer web_search and web_fetch (a stuck step, see WebLookupOffered). Off by default.</summary>
    void OfferWebLookup(bool offered) { }

    /// <summary>Where the next message's tool calls are counted, so a timed-out attempt can still say what it did. Doubles ignore it.</summary>
    void TrackActivity(StepToolActivity activity) { }

    /// <summary>
    /// Caps the answer the next message may run to, in tokens; null leaves the answer to the node. The cap is for that one
    /// message: it is cleared when the message is sent. Doubles ignore it.
    /// </summary>
    void CapAnswer(int? maxOutputTokens) { }

    Task<StepAgentReply> SendAsync(string message, string tier, string? machine, CancellationToken cancellationToken);
}

/// <summary>A tool the model called during a turn, with its arguments as text.</summary>
internal sealed record AgentToolCall(string Name, IReadOnlyDictionary<string, string?> Arguments);

internal sealed record StepAgentReply(string Text, int ToolCalls, bool EditToolCalled, IReadOnlyList<AgentToolCall>? Calls = null, int LoopGuardNotes = 0);

/// <summary>
/// Drives the real agent. Each conversation is its own session, so a step never inherits another step's
/// conversation. The requested tier goes through the router (see FleetRoutingChatClient.RunnerTierKey);
/// routing mode and an explicit machine choice determine which configured machine answers.
/// </summary>
internal sealed class FleetStepAgent(AIAgent agent) : IStepAgent
{
    internal const string Nudge =
        "Your last turn only inspected files or gave no usable result. Finish this step now: make the change it asks for with your tools. The fleet runs the approved check afterwards, and a step that names files to change is not done until the work has changed at least one of them. " + PlanRunner.ActFirst;

    public Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken cancellationToken) =>
        RunStepAsync(prompt, tier, null, cancellationToken);

    public Task<StepAgentReply> RunStepAsync(string prompt, string tier, string? machine, CancellationToken cancellationToken) =>
        OpenSession().SendAsync(prompt, tier, machine, cancellationToken);

    public IStepSession OpenSession() => new FleetStepSession(agent);

    public IStepSession OpenSession(string? role) => new FleetStepSession(agent, role);
}

internal sealed class FleetStepSession(AIAgent agent, string? role = null) : IStepSession
{
    private readonly AIAgent _agent = agent.AsBuilder().UseAIContextProviders(
        new PlanEnvironmentContextProvider(), new PlanFilesContextProvider(), new PlanContinuationContextProvider()).Build();
    private AgentSession? _session;
    private PlanStepPromptData? _promptData;
    private bool _offerDispute;

    public void ConfigurePrompt(PlanStepPromptData? data) => _promptData = data;

    public void OfferDispute(bool offered) => _offerDispute = offered;

    private bool _offerWebLookup;

    public void OfferWebLookup(bool offered) => _offerWebLookup = offered;

    private StepToolActivity? _activity;

    public void TrackActivity(StepToolActivity activity) => _activity = activity;

    private int? _answerCap;

    public void CapAnswer(int? maxOutputTokens) => _answerCap = maxOutputTokens;

    public bool HasHistory { get; private set; }

    public async Task<StepAgentReply> SendAsync(string message, string tier, string? machine, CancellationToken cancellationToken)
    {
        PlanStepPromptData? data = _promptData;
        _promptData = null;
        int? answerCap = _answerCap;
        _answerCap = null;
        _session ??= await _agent.CreateSessionAsync(cancellationToken);
        var properties = new AdditionalPropertiesDictionary { [FleetRoutingChatClient.RunnerTierKey] = tier };
        if (_activity is not null)
        {
            properties[StepToolActivity.Key] = _activity;
        }
        if (!string.IsNullOrWhiteSpace(machine))
        {
            properties[FleetRoutingChatClient.RunnerMachineKey] = machine;
        }

        if (!string.IsNullOrWhiteSpace(role))
        {
            properties[FleetRoutingChatClient.RunnerRoleKey] = role;
        }

        if (_offerDispute && string.IsNullOrWhiteSpace(role))
        {
            properties[FleetRoutingChatClient.RunnerDisputeKey] = true;
        }

        if (_offerWebLookup && string.IsNullOrWhiteSpace(role))
        {
            properties[FleetRoutingChatClient.RunnerWebKey] = true;
        }

        var options = new ChatClientAgentRunOptions(new ChatOptions
        {
            AdditionalProperties = properties,
            MaxOutputTokens = answerCap
        });
        AgentResponse response;
        try
        {
            if (data is not null)
            {
                _session.StateBag.SetValue(PlanStepPromptProvider.StateKey, data);
            }
            response = await _agent.RunAsync(message, _session, options, cancellationToken);
        }
        finally
        {
            _session.StateBag.TryRemoveValue(PlanStepPromptProvider.StateKey);
        }
        HasHistory = true;

        // Measured: a worker spent 75 s on one reply and ended with no tool call and no text (a thinking model that
        // only thought), which cost the step an attempt and sent it to the hub's queue. Asked once more in the same
        // session, it gets on with it.
        FunctionCallContent[] calls = response.Messages.SelectMany(reply => reply.Contents)
            .OfType<FunctionCallContent>()
            .ToArray();
        int toolCalls = calls.Length;
        bool editToolCalled = calls.Any(IsEditTool);
        bool readOnlyOnly = calls.Length > 0 && calls.All(call => call.Name is
            "read_file" or "list_directory" or "find_files" or "search_files" or "project_overview" or "get_plan" or "search_context");
        var seen = calls.ToList();
        // A reader role has no change to make, and an answer in words is a valid result.
        // A turn that wrote text and called no tool at all (an analysis of what is wrong, ending where the work should start) is
        // the same: measured, a small worker wrote the right diagnosis of its failing tests and stopped there, round after round.
        if (role is null or PlanRunnerToolPolicy.TestWriterRole && (calls.Length == 0 || readOnlyOnly))
        {
            response = await _agent.RunAsync(FleetStepAgent.Nudge, _session, options, cancellationToken);
            FunctionCallContent[] nudgedCalls = response.Messages.SelectMany(reply => reply.Contents)
                .OfType<FunctionCallContent>()
                .ToArray();
            toolCalls += nudgedCalls.Length;
            editToolCalled |= nudgedCalls.Any(IsEditTool);
            seen.AddRange(nudgedCalls);
        }

        return new StepAgentReply(response.Text, toolCalls, editToolCalled, seen.Select(AsToolCall).ToList(), CountLoopGuardNotes(response.Messages));
    }

    internal static int CountLoopGuardNotes(IEnumerable<ChatMessage> messages) => messages
        .SelectMany(message => message.Contents.OfType<FunctionResultContent>())
        .Count(result => result.Result?.ToString()?.Contains(ToolLoopGuard.Marker, StringComparison.Ordinal) == true);

    private static AgentToolCall AsToolCall(FunctionCallContent call) => new(
        call.Name,
        (call.Arguments ?? new Dictionary<string, object?>()).ToDictionary(
            argument => argument.Key,
            argument => argument.Value switch
            {
                null => null,
                string text => text,
                System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } element => element.GetString(),
                System.Text.Json.JsonElement element => element.GetRawText(),
                var other => other.ToString()
            },
            StringComparer.Ordinal));

    private static bool IsEditTool(FunctionCallContent call) => StepToolActivity.IsEdit(call.Name);
}
