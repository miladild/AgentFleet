namespace AgentFleet;

/// <summary>
/// One line of the run log: what the plan runner did and when. The log is what answers "what
/// happened while I was asleep" without reading the backend's log file.
/// </summary>
/// <param name="Node">The machine that answered, when known.</param>
/// <param name="Detail">Short text: what the model said it did, or the failing check's output.</param>
/// <param name="Rung">The repair ladder's rung the step was on (1 requested tier, 2 hub model, 3 fresh conversation).</param>
/// <param name="Round">
/// The round within that rung: the model works, then the runner runs the approved check. On a round-classified event it
/// is set only when the check ran, so a restart can count the rounds that really happened.
/// </param>
/// <param name="ChangedFiles">The project files the round changed (the first few), where git could tell.</param>
/// <param name="DurationSeconds">On a round-classified event: the working time of the round, its model call and its check.</param>
/// <param name="CheckBefore">On a check-healed event: the check as it was.</param>
/// <param name="CheckAfter">On a check-healed event: the check the step has from now on.</param>
/// <param name="Model">The configured model recorded when a round was classified.</param>
/// <param name="ContextCeiling">The configured context length recorded when a round was classified.</param>
/// <param name="LoopGuardNotes">The count of tool results containing the loop-guard marker for this round; null in older logs.</param>
/// <param name="OutcomeClass">On a check event: the name of the outcome class the check's run was sorted into (see OutcomeClassifier); null in older logs.</param>
/// <param name="Seconds">On a check event: how long the check ran, in seconds; null in older logs.</param>
internal sealed record PlanRunEvent(
    DateTimeOffset AtUtc,
    int? StepId,
    int? Attempt,
    string Kind,
    string? Tier,
    string? Node,
    string Detail,
    string? ModelNode = null,
    string? WorkspaceNode = null,
    string? FailureClass = null,
    string? FailureSignature = null,
    int? FailureSignatureSize = null,
    int? FilesChanged = null,
    int? ToolCalls = null,
    bool? EditToolCalled = null,
    int? Rung = null,
    int? Round = null,
    IReadOnlyList<string>? ChangedFiles = null,
    int? DurationSeconds = null,
    string? CheckBefore = null,
    string? CheckAfter = null,
    string? Model = null,
    int? ContextCeiling = null,
    int? LoopGuardNotes = null,
    string? OutcomeClass = null,
    double? Seconds = null);
