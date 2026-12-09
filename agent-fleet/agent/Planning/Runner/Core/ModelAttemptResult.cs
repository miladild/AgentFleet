namespace AgentFleet;

/// <summary>
/// What one model attempt of a step reported back: its summary and any failure, the workspace and machines it ran on, and what it
/// changed. NoModelCall is true when the machine router ended the attempt on purpose while its machines were chosen, before any
/// model was called; a result that only waits for a machine or a workspace does not carry it. EditLoopEnded is true when the round
/// was ended because the same tests kept failing after edits, so the next round starts a new conversation.
/// </summary>
internal sealed record ModelAttemptResult(
    int StepId,
    string Summary,
    string? Failure,
    bool ShouldVerify,
    bool Transient = false,
    IWorkerWorkspaceSession? Workspace = null,
    string? WorkspaceFailure = null,
    string? Machine = null,
    string? ModelNode = null,
    bool ReroutableWorkspaceFailure = false,
    int ToolCalls = 0,
    bool EditToolCalled = false,
    int? LoopGuardNotes = null,
    WorkSnapshot? WorkBefore = null,
    Exception? FailureException = null,
    IStepSession? Session = null,
    ModelBlocker? Blocker = null,
    bool TimedOut = false,
    TestDisputeCall? Dispute = null,
    bool Stalled = false,
    bool NoModelCall = false,
    bool EditLoopEnded = false);
