namespace AgentFleet;

/// <summary>Runs one focused piece of work with a model of the requested tier.</summary>
internal interface IStepAgent
{
    /// <summary>Runs one message as a fresh conversation and returns the model's reply.</summary>
    Task<StepAgentReply> RunStepAsync(string prompt, string tier, CancellationToken cancellationToken);

    /// <summary>Runs one message as a fresh conversation on the named machine. Doubles that have no machines ignore it.</summary>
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

    /// <summary>Sets the prompt data that the next message is built from. Doubles ignore it.</summary>
    void ConfigurePrompt(PlanStepPromptData? data) { }

    /// <summary>Whether the next message may offer dispute_test (an ordinary step while frozen tests are in play). Off by default.</summary>
    void OfferDispute(bool offered) { }

    /// <summary>Whether the next message offers web_search and web_fetch: the same for every message of a step, so the tool list does not change part-way (see WebLookupOffered). Off by default.</summary>
    void OfferWebLookup(bool offered) { }

    /// <summary>Where the next message's tool calls are counted, so a timed-out attempt can still say what it did. Doubles ignore it.</summary>
    void TrackActivity(StepToolActivity activity) { }

    /// <summary>
    /// Caps the answer the next message may run to, in tokens; null leaves the answer to the node. The cap is for that one
    /// message: it is cleared when the message is sent. Doubles ignore it.
    /// </summary>
    void CapAnswer(int? maxOutputTokens) { }

    /// <summary>Sends one message in this conversation, on the given tier and machine, and returns the reply.</summary>
    Task<StepAgentReply> SendAsync(string message, string tier, string? machine, CancellationToken cancellationToken);
}

/// <summary>A tool the model called during a turn, with its arguments as text.</summary>
internal sealed record AgentToolCall(string Name, IReadOnlyDictionary<string, string?> Arguments);

/// <summary>The model's reply to one message: its text, how many tool calls it made, whether one of them was an edit, and its loop-guard notes.</summary>
internal sealed record StepAgentReply(string Text, int ToolCalls, bool EditToolCalled, IReadOnlyList<AgentToolCall>? Calls = null, int LoopGuardNotes = 0);
