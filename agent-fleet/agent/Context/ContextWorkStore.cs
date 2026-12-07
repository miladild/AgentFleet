using System.Text.Json;
using Microsoft.Data.Sqlite;
using static AgentFleet.ContextDatabase;
using static AgentFleet.ContextEventStore;

namespace AgentFleet;

/// <summary>
/// Tasks, handoffs, checkpoints and summaries recorded for a context. Each write runs in one transaction that creates
/// the context row when it is missing and updates the context's last-changed time.
/// </summary>
internal sealed class ContextWorkStore
{
    private readonly ContextDatabase _database;

    /// <summary>Creates the task, handoff, checkpoint and summary store over the shared database.</summary>
    public ContextWorkStore(ContextDatabase database)
    {
        _database = database;
    }

    /// <summary>Creates the task, or updates it when its id is already stored.</summary>
    public void UpsertTask(string contextId, string taskId, FleetTaskDetails details)
    {
        (string kind, string status, string title, string? parentTaskId) = details;
        ValidateContextId(contextId);
        if (string.IsNullOrWhiteSpace(taskId))
        {
            throw new ArgumentException("Task id is required.", nameof(taskId));
        }

        lock (_database.WriteLock)
        {
            using SqliteConnection connection = _database.OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            ContextDatabase.EnsureContextRow(transaction, contextId);
            string now = Format(DateTimeOffset.UtcNow);
            transaction.Execute("""
                INSERT INTO tasks(id, context_id, kind, parent_task_id, status, title, created_utc, updated_utc)
                VALUES(@id, @context, @kind, @parent, @status, @title, @now, @now)
                ON CONFLICT(id) DO UPDATE SET
                    context_id=excluded.context_id,
                    kind=excluded.kind,
                    parent_task_id=excluded.parent_task_id,
                    status=excluded.status,
                    title=excluded.title,
                    updated_utc=excluded.updated_utc;
                """,
                ("@id", taskId),
                ("@context", contextId),
                ("@kind", kind),
                ("@parent", (object?)parentTaskId ?? DBNull.Value),
                ("@status", status),
                ("@title", title),
                ("@now", now));
            ContextDatabase.TouchContext(transaction, contextId);
            transaction.Commit();
        }
    }

    /// <summary>Stores a handoff envelope as JSON under a new id and returns the saved record.</summary>
    public FleetHandoffRecord SaveHandoff(HandoffEnvelope envelope)
    {
        ValidateContextId(envelope.ContextId);
        string id = Guid.NewGuid().ToString("N");
        lock (_database.WriteLock)
        {
            using SqliteConnection connection = _database.OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            ContextDatabase.EnsureContextRow(transaction, envelope.ContextId);
            transaction.Execute(
                "INSERT INTO handoffs(id, context_id, task_id, created_utc, envelope_json) VALUES(@id,@context,@task,@created,@json);",
                ("@id", id),
                ("@context", envelope.ContextId),
                ("@task", envelope.TaskId),
                ("@created", Format(envelope.CreatedAtUtc)),
                ("@json", JsonSerializer.Serialize(envelope, JsonOptions)));
            ContextDatabase.TouchContext(transaction, envelope.ContextId);
            transaction.Commit();
        }

        return new FleetHandoffRecord(id, envelope.ContextId, envelope.TaskId, envelope.CreatedAtUtc, envelope);
    }

    /// <summary>Lists the newest handoffs of a context first. The limit is kept between 1 and 100.</summary>
    public IReadOnlyList<FleetHandoffRecord> ListHandoffs(string contextId, int limit = 20) => _database.Read(connection => connection.Query(
        "SELECT id, context_id, task_id, created_utc, envelope_json FROM handoffs WHERE context_id=@context ORDER BY created_utc DESC LIMIT @limit;",
        ReadHandoffRecord,
        ("@context", contextId),
        ("@limit", Math.Clamp(limit, 1, 100))));

    private static FleetHandoffRecord ReadHandoffRecord(SqliteDataReader reader)
    {
        HandoffEnvelope envelope = JsonSerializer.Deserialize<HandoffEnvelope>(reader.GetString(4), JsonOptions)!;
        return new FleetHandoffRecord(reader.GetString(0), reader.GetString(1), reader.GetString(2), ParseTime(reader.GetString(3)), envelope);
    }

    /// <summary>
    /// Appends a checkpoint with the next sequence number of the context and records a checkpoint event for it. A
    /// JSON element is stored as the text the caller holds, so its shape is kept as it was written.
    /// </summary>
    public FleetCheckpoint SaveCheckpoint(string contextId, string? taskId, string kind, object state)
    {
        ValidateContextId(contextId);
        string id = Guid.NewGuid().ToString("N");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string json = state is JsonElement element ? element.GetRawText() : JsonSerializer.Serialize(state, JsonOptions);
        long sequence;
        lock (_database.WriteLock)
        {
            using SqliteConnection connection = _database.OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            ContextDatabase.EnsureContextRow(transaction, contextId);
            sequence = (long)transaction.Scalar(
                "SELECT COALESCE(MAX(sequence), 0) + 1 FROM checkpoints WHERE context_id=@context;",
                ("@context", contextId))!;
            transaction.Execute(
                "INSERT INTO checkpoints(id, context_id, task_id, sequence, kind, created_utc, state_json) VALUES(@id,@context,@task,@sequence,@kind,@created,@state);",
                ("@id", id),
                ("@context", contextId),
                ("@task", (object?)taskId ?? DBNull.Value),
                ("@sequence", sequence),
                ("@kind", kind),
                ("@created", Format(now)),
                ("@state", json));
            InsertEvent(connection, transaction, new EventRow(contextId, FleetContextEventKind.Checkpoint, now,
                JsonSerializer.Serialize(new { checkpointId = id, sequence, kind }, JsonOptions), TaskId: taskId, Actor: "system", Agent: "fleet"));
            ContextDatabase.TouchContext(transaction, contextId);
            transaction.Commit();
        }

        using JsonDocument document = JsonDocument.Parse(json);
        return new FleetCheckpoint(id, contextId, taskId, sequence, kind, now, document.RootElement.Clone());
    }

    /// <summary>Returns the checkpoint with the highest sequence number of a context, or null when it has none.</summary>
    public FleetCheckpoint? LatestCheckpoint(string contextId) => _database.Read(connection => connection.Query(
        "SELECT id, context_id, task_id, sequence, kind, created_utc, state_json FROM checkpoints WHERE context_id=@context ORDER BY sequence DESC LIMIT 1;",
        ReadCheckpoint,
        ("@context", contextId)).FirstOrDefault());

    private static FleetCheckpoint ReadCheckpoint(SqliteDataReader reader)
    {
        using JsonDocument document = JsonDocument.Parse(reader.GetString(6));
        return new FleetCheckpoint(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetInt64(3), reader.GetString(4), ParseTime(reader.GetString(5)), document.RootElement.Clone());
    }

    /// <summary>
    /// Stores a compaction summary of a context under the next version number and records a compaction event that
    /// names the events the summary was made from.
    /// </summary>
    public FleetContextSummaryRecord SaveSummary(string contextId, long startSequence, long endSequence, string text, IReadOnlyList<long> sourceEventIds)
    {
        ValidateContextId(contextId);
        string id = Guid.NewGuid().ToString("N");
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int version;
        lock (_database.WriteLock)
        {
            using SqliteConnection connection = _database.OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            ContextDatabase.EnsureContextRow(transaction, contextId);
            version = Convert.ToInt32((long)transaction.Scalar(
                "SELECT COALESCE(MAX(version), 0) + 1 FROM summaries WHERE context_id=@context;",
                ("@context", contextId))!, System.Globalization.CultureInfo.InvariantCulture);
            transaction.Execute(
                "INSERT INTO summaries(id, context_id, start_sequence, end_sequence, version, created_utc, text, source_event_ids_json) VALUES(@id,@context,@start,@end,@version,@created,@text,@sources);",
                ("@id", id),
                ("@context", contextId),
                ("@start", startSequence),
                ("@end", endSequence),
                ("@version", version),
                ("@created", Format(now)),
                ("@text", text),
                ("@sources", JsonSerializer.Serialize(sourceEventIds, JsonOptions)));
            InsertEvent(connection, transaction, new EventRow(contextId, FleetContextEventKind.Compaction, now,
                JsonSerializer.Serialize(new { summaryId = id, startSequence, endSequence, version, sourceEventIds }, JsonOptions), Actor: "system", Agent: "fleet"));
            transaction.Commit();
        }

        return new FleetContextSummaryRecord(id, contextId, startSequence, endSequence, version, now, text, sourceEventIds);
    }

    /// <summary>Returns the summary with the highest version of a context, or null when it has none.</summary>
    public FleetContextSummaryRecord? LatestSummary(string contextId) => _database.Read(connection => connection.Query(
        "SELECT id, context_id, start_sequence, end_sequence, version, created_utc, text, source_event_ids_json FROM summaries WHERE context_id=@context ORDER BY version DESC LIMIT 1;",
        ReadSummaryRecord,
        ("@context", contextId)).FirstOrDefault());

    private static FleetContextSummaryRecord ReadSummaryRecord(SqliteDataReader reader)
    {
        IReadOnlyList<long> ids = JsonSerializer.Deserialize<List<long>>(reader.GetString(7), JsonOptions) ?? [];
        return new FleetContextSummaryRecord(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3),
            reader.GetInt32(4), ParseTime(reader.GetString(5)), reader.GetString(6), ids);
    }

    /// <summary>Lists the tasks of a context, oldest first.</summary>
    public IReadOnlyList<FleetTaskRecord> ListTasks(string contextId) => _database.Read(connection => connection.Query("""
        SELECT id, context_id, kind, parent_task_id, status, title, created_utc, updated_utc
        FROM tasks WHERE context_id=@context ORDER BY created_utc ASC, id ASC;
        """, reader => new FleetTaskRecord(
            reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4), reader.GetString(5), ParseTime(reader.GetString(6)), ParseTime(reader.GetString(7))),
        ("@context", contextId)));

    /// <summary>The newest handoff addressed to <paramref name="taskId"/>, else the newest of the context.</summary>
    public FleetHandoffRecord? LatestHandoff(string contextId, string? taskId)
    {
        IReadOnlyList<FleetHandoffRecord> all = ListHandoffs(contextId, 100);
        return (taskId is null ? null : all.FirstOrDefault(record => record.TaskId == taskId)) ?? all.FirstOrDefault();
    }
}
