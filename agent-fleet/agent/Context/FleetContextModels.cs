using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The kinds of entry the durable record stores. The values are written to the database, so they must not change.
/// </summary>
internal static class FleetContextEventKind
{
    /// <summary>A chat message the user or the assistant wrote.</summary>
    public const string Message = "message";

    /// <summary>A change to a message that was already recorded.</summary>
    public const string MessageUpdated = "message-updated";

    /// <summary>A request that started a run, with its surface and how many messages it carried.</summary>
    public const string RunInput = "run-input";

    /// <summary>The text an assistant produced in one model call.</summary>
    public const string AssistantOutput = "assistant-output";

    /// <summary>A tool the backend called, with the arguments it was given.</summary>
    public const string ToolCall = "tool-call";

    /// <summary>What a tool returned.</summary>
    public const string ToolResult = "tool-result";

    /// <summary>Which machine a call was sent to, and why.</summary>
    public const string Route = "route";

    /// <summary>A pinned decision or constraint that later agents must respect.</summary>
    public const string Decision = "decision";

    /// <summary>The result of a check command.</summary>
    public const string Verification = "verification";

    /// <summary>A failure, from the fleet itself or from a tool.</summary>
    public const string Error = "error";

    /// <summary>A plan step moving to another phase.</summary>
    public const string PlanTransition = "plan-transition";

    /// <summary>A file that earlier work produced and the record kept.</summary>
    public const string ArtifactPublished = "artifact-published";

    /// <summary>A recorded file whose content on disk no longer matches the recorded hash.</summary>
    public const string ArtifactDiverged = "artifact-diverged";

    /// <summary>A saved snapshot of a run's state.</summary>
    public const string Checkpoint = "checkpoint";

    /// <summary>A summary that stands in for older events.</summary>
    public const string Compaction = "compaction";

    /// <summary>The context that was handed to a model call.</summary>
    public const string ContextAssembled = "context-assembled";

    /// <summary>The user's thumbs up or down on an answer.</summary>
    public const string Feedback = "feedback";
}

/// <summary>One chat in the record: its title, status, size and when it was last active.</summary>
internal sealed record FleetContextSummary(
    string Id,
    string Title,
    string Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int MessageCount,
    int EventCount,
    long? LastCheckpointSequence);

/// <summary>How big the record is on disk and how much is in it.</summary>
internal sealed record FleetContextStorage(
    long Bytes,
    int Contexts,
    int Chats,
    long Events,
    DateTimeOffset? OldestActivityUtc);

/// <summary>A task inside a conversation, with its parent task when it was split out of another.</summary>
internal sealed record FleetTaskRecord(
    string Id,
    string ContextId,
    string Kind,
    string? ParentTaskId,
    string Status,
    string Title,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// One entry in the record: its sequence id, the task and chat it belongs to, the kind, who acted and on which
/// machine, when, and its payload. A pinned entry is handed to every later agent.
/// </summary>
internal sealed record FleetContextEvent(
    long Id,
    string ContextId,
    string? TaskId,
    string Kind,
    string? Actor,
    string? Agent,
    string? Node,
    DateTimeOffset AtUtc,
    JsonElement Payload,
    bool Pinned);

/// <summary>
/// A file that earlier work produced or read, recorded with its hash so a later check can tell whether it changed.
/// </summary>
internal sealed record FleetArtifact(
    string Id,
    string ContextId,
    string? TaskId,
    long? ProducingEventId,
    string Path,
    string MediaType,
    string? Sha256,
    long? Length,
    int Version,
    DateTimeOffset CreatedAtUtc,
    bool Exists,
    bool MatchesRecordedHash,
    JsonElement? Metadata);

/// <summary>
/// The handoff one step leaves for the next: its goal, constraints, what was done, what is still open, and the next action.
/// </summary>
internal sealed record HandoffEnvelope(
    int Version,
    string ContextId,
    string TaskId,
    string? FromAgent,
    string? ToAgent,
    DateTimeOffset CreatedAtUtc,
    string Goal,
    string CurrentTask,
    IReadOnlyList<string> Constraints,
    IReadOnlyList<string> Decisions,
    IReadOnlyList<string> CompletedWork,
    IReadOnlyList<string> ArtifactIds,
    IReadOnlyList<string> VerificationEvidence,
    IReadOnlyList<string> OpenQuestions,
    IReadOnlyList<string> Risks,
    string NextAction,
    string CompletionCondition,
    IReadOnlyList<long> SourceEventIds);

/// <summary>A stored handoff, with the task it belongs to and its envelope.</summary>
internal sealed record FleetHandoffRecord(
    string Id,
    string ContextId,
    string TaskId,
    DateTimeOffset CreatedAtUtc,
    HandoffEnvelope Envelope);

/// <summary>A saved snapshot of a run's state at one point in the record.</summary>
internal sealed record FleetCheckpoint(
    string Id,
    string ContextId,
    string? TaskId,
    long Sequence,
    string Kind,
    DateTimeOffset CreatedAtUtc,
    JsonElement State);

/// <summary>A stored summary that stands in for the events from the start sequence to the end sequence.</summary>
internal sealed record FleetContextSummaryRecord(
    string Id,
    string ContextId,
    long StartSequence,
    long EndSequence,
    int Version,
    DateTimeOffset CreatedAtUtc,
    string Text,
    IReadOnlyList<long> SourceEventIds);

/// <summary>
/// Everything the inspector shows for one chat: the chat itself, its recent events, handoffs, files, latest checkpoint
/// and summary, the preview of what an agent would be given, and optionally the pinned entries.
/// </summary>
internal sealed record FleetContextInspection(
    FleetContextSummary Context,
    IReadOnlyList<FleetContextEvent> RecentEvents,
    IReadOnlyList<FleetHandoffRecord> Handoffs,
    IReadOnlyList<FleetArtifact> Artifacts,
    FleetCheckpoint? LatestCheckpoint,
    FleetContextSummaryRecord? LatestSummary,
    ContextAssemblyPreview Preview,
    IReadOnlyList<FleetContextEvent>? Pinned = null);

/// <summary>The assembled context text and the ids it drew on, with whether it was cut to fit the budget.</summary>
internal sealed record ContextAssemblyPreview(
    string ContextId,
    string? TaskId,
    string Text,
    IReadOnlyList<long> EventIds,
    IReadOnlyList<string> ArtifactIds,
    bool WasTruncated);

/// <summary>
/// The assembled context in two parts. The stable part (rules, pinned decisions, handoff, summary) only changes when someone records
/// something, so it can lead the prompt and be reused by the model server. The tail part (files checked against the disk, recent
/// checks and errors) can differ on every call, so it goes at the very end of the prompt.
/// </summary>
/// <param name="Whole">Both parts as one preview: the stable text, a blank line, the tail text, and every id used.</param>
/// <param name="Stable">The part that leads the prompt. Empty when the record holds nothing.</param>
/// <param name="Tail">The part that ends the prompt. Empty when there is nothing volatile to say.</param>
internal sealed record ContextAssemblyParts(ContextAssemblyPreview Whole, string Stable, string Tail);

/// <summary>
/// The result of checking a recorded file against the disk: whether it exists, whether its hash matches the recorded
/// one, and both hashes.
/// </summary>
internal sealed record ArtifactVerification(
    string ArtifactId,
    string Path,
    bool Exists,
    bool MatchesRecordedHash,
    string? RecordedSha256,
    string? CurrentSha256);
