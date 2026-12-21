#pragma warning disable MAAI001

using System.Text.Json;
using Microsoft.Agents.AI;

namespace AgentFleet;

/// <summary>
/// The durable, application-owned context journal. SQLite is the authority for
/// conversations, observable events, handoffs, artifacts, checkpoints, and the
/// framework's provider-specific AgentSession state. The store is a thin facade: the database file, the chats,
/// events, messages, tasks and checkpoints, recorded files, maintenance and agent sessions each live in their own class.
/// </summary>
internal sealed class FleetContextStore : AgentSessionStore
{
    private readonly ContextDatabase _database;
    private readonly ContextCatalog _catalog;
    private readonly ContextEventStore _events;
    private readonly ContextMessageStore _messages;
    private readonly ContextWorkStore _work;
    private readonly ContextArtifactStore _artifacts;
    private readonly ContextStorageMaintenance _maintenance;
    private readonly ContextSessionStore _sessions;

    /// <summary>
    /// Opens the database in the configured contexts folder and creates it when needed. A damaged file is moved aside
    /// and a new one started, so the backend keeps running. Legacy JSON session files are imported afterwards.
    /// </summary>
    public FleetContextStore(IConfiguration configuration)
    {
        string directory = configuration["FLEET_CONTEXTS_DIR"]
            ?? Path.Combine(AppContext.BaseDirectory, "contexts");
        string legacySessionsDirectory = configuration["FLEET_SESSIONS_DIR"]
            ?? Path.Combine(AppContext.BaseDirectory, "sessions");

        _database = new ContextDatabase(directory);
        _catalog = new ContextCatalog(_database);
        _events = new ContextEventStore(_database);
        _messages = new ContextMessageStore(_database);
        _work = new ContextWorkStore(_database);
        _artifacts = new ContextArtifactStore(_database, _events);
        _maintenance = new ContextStorageMaintenance(_database);
        _sessions = new ContextSessionStore(_database, _catalog, _messages, _work, legacySessionsDirectory);
        _sessions.MigrateLegacySessions();
    }

    /// <summary>The full path of the SQLite database file.</summary>
    internal string DatabasePath => _database.DatabasePath;

    /// <summary>Where a damaged database was moved to at startup, or null if it was healthy.</summary>
    internal string? RecoveredFrom => _database.RecoveredFrom;

    /// <summary>
    /// Creates the chat when it is missing and sets its title when a non-blank one is given. Returns the chat's summary.
    /// </summary>
    public FleetContextSummary EnsureContext(string contextId, string? title = null) => _catalog.EnsureContext(contextId, title);

    /// <summary>Lists every chat with its size and counts, the most recently active first.</summary>
    public IReadOnlyList<FleetContextSummary> ListContexts() => _catalog.ListContexts();

    /// <summary>Reads one chat's summary, or null when the id is not a valid context id or the chat does not exist.</summary>
    public FleetContextSummary? GetContext(string contextId) => _catalog.GetContext(contextId);

    /// <summary>Appends one event to a chat, creating the chat when needed, and returns the event's id. A payload that is already JSON is stored as it is.</summary>
    public long AppendEvent(string contextId, string kind, object? payload, FleetEventAttribution? attribution = null) =>
        _events.AppendEvent(contextId, kind, payload, attribution);

    /// <summary>Returns the newest events of a chat, oldest first.</summary>
    public IReadOnlyList<FleetContextEvent> RecentEvents(string contextId, int limit = 80) => _events.RecentEvents(contextId, limit);

    /// <summary>Returns the newest events of a chat whose payload contains the text, oldest first.</summary>
    public IReadOnlyList<FleetContextEvent> SearchEvents(string contextId, string query, int limit = 40) => _events.SearchEvents(contextId, query, limit);

    /// <summary>Reads one event of a chat by its id, or null when it is not there.</summary>
    public FleetContextEvent? GetEvent(string contextId, long eventId) => _events.GetEvent(contextId, eventId);

    /// <summary>Returns the newest events of the given kinds in a chat, oldest first, optionally only the pinned ones.</summary>
    public IReadOnlyList<FleetContextEvent> EventsOfKinds(string contextId, IReadOnlyCollection<string> kinds, int limit = 40, bool pinnedOnly = false) =>
        _events.EventsOfKinds(contextId, kinds, limit, pinnedOnly);

    /// <summary>Thumbs up and down given in the chats, counted per machine that answered, across every conversation.</summary>
    public IReadOnlyList<FeedbackCount> FeedbackByNode() => _events.FeedbackByNode();

    /// <summary>Every event of a context, oldest first. For compaction and export, not for prompts.</summary>
    public IReadOnlyList<FleetContextEvent> AllEvents(string contextId, long afterEventId = 0, int limit = 20000) =>
        _events.AllEvents(contextId, afterEventId, limit);

    /// <summary>Pins or unpins one event of a chat. Returns true when the event was found.</summary>
    public bool PinEvent(string contextId, long eventId, bool pinned) => _events.PinEvent(contextId, eventId, pinned);

    /// <summary>Saves a chat's full message list as its transcript and journals each new or changed message. Returns the chat's session summary.</summary>
    public SessionSummary UpsertMessages(string contextId, string? title, JsonElement messages, string surface = "unknown") =>
        _messages.UpsertMessages(contextId, title, messages, surface);

    /// <summary>
    /// Records a client's messages in the journal, each once (by id and content), without replacing the
    /// visible transcript.
    /// </summary>
    public void JournalMessages(string contextId, JsonElement messages, string surface = "unknown") =>
        _messages.JournalMessages(contextId, messages, surface);

    /// <summary>Removes a chat from the sessions list without touching the record behind it (plans, handoffs, files).</summary>
    public bool ClearMessages(string contextId) => _messages.ClearMessages(contextId);

    /// <summary>Creates the task, or updates it when its id is already stored.</summary>
    public void UpsertTask(string contextId, string taskId, FleetTaskDetails details) => _work.UpsertTask(contextId, taskId, details);

    /// <summary>Stores a handoff envelope as JSON under a new id and returns the saved record.</summary>
    public FleetHandoffRecord SaveHandoff(HandoffEnvelope envelope) => _work.SaveHandoff(envelope);

    /// <summary>Lists the newest handoffs of a context first. The limit is kept between 1 and 100.</summary>
    public IReadOnlyList<FleetHandoffRecord> ListHandoffs(string contextId, int limit = 20) => _work.ListHandoffs(contextId, limit);

    /// <summary>Appends a checkpoint with the next sequence number of the context and records a checkpoint event for it.</summary>
    public FleetCheckpoint SaveCheckpoint(string contextId, string? taskId, string kind, object state) =>
        _work.SaveCheckpoint(contextId, taskId, kind, state);

    /// <summary>Returns the checkpoint with the highest sequence number of a context, or null when it has none.</summary>
    public FleetCheckpoint? LatestCheckpoint(string contextId) => _work.LatestCheckpoint(contextId);

    /// <summary>Stores a compaction summary of a context under the next version number and records a compaction event.</summary>
    public FleetContextSummaryRecord SaveSummary(string contextId, long startSequence, long endSequence, string text, IReadOnlyList<long> sourceEventIds) =>
        _work.SaveSummary(contextId, startSequence, endSequence, text, sourceEventIds);

    /// <summary>Returns the summary with the highest version of a context, or null when it has none.</summary>
    public FleetContextSummaryRecord? LatestSummary(string contextId) => _work.LatestSummary(contextId);

    /// <summary>Lists the tasks of a context, oldest first.</summary>
    public IReadOnlyList<FleetTaskRecord> ListTasks(string contextId) => _work.ListTasks(contextId);

    /// <summary>The newest handoff addressed to <paramref name="taskId"/>, else the newest of the context.</summary>
    public FleetHandoffRecord? LatestHandoff(string contextId, string? taskId) => _work.LatestHandoff(contextId, taskId);

    /// <summary>Saves a new version of a file as it is on disk now, with its hash and size, and writes the matching event.</summary>
    public FleetArtifact RecordArtifact(string contextId, string? taskId, string path, string mediaType = "text/plain", object? metadata = null) =>
        _artifacts.RecordArtifact(contextId, taskId, path, mediaType, metadata);

    /// <summary>Lists the recorded versions of a chat's files, newest first, each checked against the disk as it is read.</summary>
    public IReadOnlyList<FleetArtifact> ListArtifacts(string contextId, int limit = 100) => _artifacts.ListArtifacts(contextId, limit);

    /// <summary>The newest recorded version of each file, checked against the disk. Older versions are history, not drift.</summary>
    public IReadOnlyList<FleetArtifact> LatestArtifacts(string contextId, int limit = 500, int maxFiles = int.MaxValue) =>
        _artifacts.LatestArtifacts(contextId, limit, maxFiles);

    /// <summary>Checks the newest version of each recorded file, optionally only for one task, and reports whether each still matches the disk.</summary>
    public IReadOnlyList<ArtifactVerification> VerifyArtifacts(string contextId, string? taskId = null) => _artifacts.VerifyArtifacts(contextId, taskId);

    /// <summary>Compares the newest recorded version of every file with what is on disk now and notes each distinct divergence in the journal once.</summary>
    public IReadOnlyList<ArtifactVerification> RecordArtifactDivergences(string contextId, string? taskId = null) =>
        _artifacts.RecordArtifactDivergences(contextId, taskId);

    /// <summary>Deletes one chat and its agent sessions, then flushes the deletion out of the write-ahead log. Returns false when the id is not valid or the chat did not exist.</summary>
    public bool DeleteContext(string contextId) => _maintenance.DeleteContext(contextId);

    /// <summary>Reads the size of the database on disk and the counts of chats, chats with messages, and events.</summary>
    public FleetContextStorage Storage() => _maintenance.Storage();

    /// <summary>Contexts in which nothing has happened since <paramref name="cutoff"/>, oldest first.</summary>
    public IReadOnlyList<FleetContextSummary> ContextsIdleSince(DateTimeOffset cutoff) => _maintenance.ContextsIdleSince(cutoff);

    /// <summary>Deletes several contexts, and everything recorded under them, in one transaction.</summary>
    public int DeleteContexts(IReadOnlyCollection<string> contextIds) => _maintenance.DeleteContexts(contextIds);

    /// <summary>Keeps the newest <paramref name="keepPerContext"/> delivered context blocks of each context and deletes the older ones.</summary>
    public int TrimDeliveries(int keepPerContext) => _maintenance.TrimDeliveries(keepPerContext);

    /// <summary>Hands the space of deleted records back to the disk. Rewrites the whole file, so it runs after a cleanup, never on a request.</summary>
    public void Shrink() => _maintenance.Shrink();

    /// <summary>Reads a chat's session record (title, times and messages), or null when the id is not valid or the chat does not exist.</summary>
    public SessionRecord? GetSessionRecord(string contextId) => _sessions.GetSessionRecord(contextId);

    /// <summary>The chats that have messages, newest first: what the Sessions list shows.</summary>
    public IReadOnlyList<SessionSummary> ListSessions() => _sessions.ListSessions();

    /// <summary>Saves the agent's session state for a chat. For a valid chat id it also makes sure the chat exists and records a checkpoint.</summary>
    public override ValueTask SaveSessionAsync(AIAgent agent, AgentSessionStoreKey key, AgentSession session, CancellationToken cancellationToken = default) =>
        _sessions.SaveSessionAsync(agent, key, session, cancellationToken);

    /// <summary>Loads the agent's saved session for a chat. A session that was never saved comes back as a fresh one, as the framework's own stores do.</summary>
    public override ValueTask<AgentSession?> GetSessionAsync(AIAgent agent, AgentSessionStoreKey key, CancellationToken cancellationToken = default) =>
        _sessions.GetSessionAsync(agent, key, cancellationToken);
}

/// <summary>The thumbs up and thumbs down count given on the answers one machine produced.</summary>
internal sealed record FeedbackCount(string Node, int Up, int Down);
