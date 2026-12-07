
namespace AgentFleet.Tests;

/// <summary>One message sent to a fake conversation: which one, which message of it, and where it went.</summary>
internal sealed record FakeStepCall(int Session, int Message, string Tier, string Text, string? Machine);

/// <summary>One scratch check the runner asked the worker manager for: the plan and step, the machine, the session, the overlay and the command.</summary>
internal sealed record FakeScratchCall(string PlanId, int StepId, string Machine, IWorkerWorkspaceSession Workspace,
    IReadOnlyDictionary<string, byte[]?> Overlay, string Command);

/// <summary>
/// A stand-in for the model. By default a call reports that the model used a tool and edited a file, as a model that
/// works does; a test that needs a model that only reads, or edits on some machines only, sets <see cref="ToolsOf"/>.
/// Every conversation it opens is kept in <see cref="Sessions"/>, with the messages that went into it.
/// </summary>
internal sealed class FakeStepAgent(
    Func<string, string, CancellationToken, Task<string>> run,
    int toolCalls = 1,
    bool editToolCalled = true) : IStepAgent
{
    private readonly object _gate = new();

    public List<(string Tier, string Prompt, string? Machine)> Calls { get; } = [];

    public List<FakeStepSession> Sessions { get; } = [];

    /// <summary>What a call reports about the model's tool use: tool calls made, and whether one edited a file.</summary>
    public Func<FakeStepCall, (int ToolCalls, bool EditToolCalled)>? ToolsOf { get; init; }

    /// <summary>The tools a step's model is seen calling in a reply (report_blocker).</summary>
    public Func<FakeStepCall, IReadOnlyList<AgentToolCall>>? CallsOf { get; init; }

    /// <summary>The number of loop-guard result notes reported by a reply.</summary>
    public Func<FakeStepCall, int>? LoopGuardNotesOf { get; init; }

    /// <summary>
    /// How the auditor of a check answers (a conversation opened with the check-audit role). By default it answers in words
    /// and proposes nothing, which is what a model does when it finds the check sound.
    /// </summary>
    public Func<FakeAuditCall, StepAgentReply>? Auditor { get; init; }

    /// <summary>Every message that went to an auditor, oldest first.</summary>
    public List<FakeAuditCall> Audits { get; } = [];

    public IStepSession OpenSession(string? role)
    {
        if (role is not (null or PlanRunnerToolPolicy.FileRewriteRole))
        {
            return new FakeAuditSession(this, role);
        }

        // A rewrite is a step call like any other, asked without tools.
        IStepSession session = OpenSession();
        ((FakeStepSession)session).Role = role;
        return session;
    }

    internal StepAgentReply Audit(FakeAuditCall call)
    {
        lock (_gate)
        {
            Audits.Add(call);
        }

        return Auditor?.Invoke(call) ?? new StepAgentReply("The check is sound.", 0, false);
    }

    internal static StepAgentReply Proposes(string check, string why = "the check could not run") =>
        new(string.Empty, 1, false, [new AgentToolCall("propose_check", new Dictionary<string, string?> { ["check"] = check, ["why"] = why })]);

    /// <summary>A stand-in model that answers every message with the same reply.</summary>
    internal static FakeStepAgent Replying(string reply = "Done.") => new((_, _, _) => Task.FromResult(reply));

    public Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken cancellationToken)
        => RunStepAsync(prompt, tier, null, cancellationToken);

    public Task<StepAgentReply> RunStepAsync(string prompt, string tier, string? machine, CancellationToken cancellationToken)
        => OpenSession().SendAsync(prompt, tier, machine, cancellationToken);

    public IStepSession OpenSession()
    {
        lock (_gate)
        {
            var session = new FakeStepSession(this, Sessions.Count);
            Sessions.Add(session);
            return session;
        }
    }

    internal async Task<StepAgentReply> SendAsync(FakeStepSession session, string message, string tier, string? machine, CancellationToken cancellationToken)
    {
        FakeStepCall call;
        lock (_gate)
        {
            call = new FakeStepCall(session.Index, session.Messages.Count, tier, message, machine);
            session.Messages.Add(call);
            Calls.Add((tier, message, machine));
        }

        string text = await run(message, tier, cancellationToken);
        (int tools, bool edited) = ToolsOf?.Invoke(call) ?? (toolCalls, editToolCalled);
        return new StepAgentReply(text, tools, edited, CallsOf?.Invoke(call), LoopGuardNotesOf?.Invoke(call) ?? 0);
    }
}

/// <summary>
/// One message to a check auditor: the role of its conversation, the model it was sent to, its text, and the answer cap it was
/// sent with (null when none was set).
/// </summary>
internal sealed record FakeAuditCall(string Role, int Number, string Tier, string Message, string? Machine, int? MaxOutputTokens = null);

internal sealed class FakeAuditSession(FakeStepAgent owner, string role) : IStepSession
{
    private int _messages;
    private int? _answerCap;

    public bool HasHistory { get; private set; }

    public void CapAnswer(int? maxOutputTokens) => _answerCap = maxOutputTokens;

    public Task<StepAgentReply> SendAsync(string message, string tier, string? machine, CancellationToken cancellationToken)
    {
        int? cap = _answerCap;
        _answerCap = null;
        StepAgentReply reply = owner.Audit(new FakeAuditCall(role, ++_messages, tier, message, machine, cap));
        HasHistory = true;
        return Task.FromResult(reply);
    }
}

internal sealed class FakeStepSession(FakeStepAgent owner, int index) : IStepSession
{
    private PlanStepPromptData? _promptData;

    public void ConfigurePrompt(PlanStepPromptData? data) => _promptData = data;

    /// <summary>What the runner offered dispute_test in each message, oldest first.</summary>
    public List<bool> DisputeOffers { get; } = [];

    public void OfferDispute(bool offered) => DisputeOffers.Add(offered);

    /// <summary>What the runner offered the web lookup tools in each message, oldest first.</summary>
    public List<bool> WebLookupOffers { get; } = [];

    public void OfferWebLookup(bool offered) => WebLookupOffers.Add(offered);

    public int Index => index;

    public string? Role { get; set; }

    public List<FakeStepCall> Messages { get; } = [];

    /// <summary>As in the real conversation: a message that failed left nothing in it.</summary>
    public bool HasHistory { get; private set; }

    public async Task<StepAgentReply> SendAsync(string message, string tier, string? machine, CancellationToken cancellationToken)
    {
        PlanStepPromptData? data = _promptData;
        _promptData = null;
        if (data is not null)
        {
            message = await PlanPromptComposition.ComposeAsync(message, data);
        }
        StepAgentReply reply = await owner.SendAsync(this, message, tier, machine, cancellationToken);
        HasHistory = true;
        return reply;
    }
}
