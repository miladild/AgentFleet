using System.Text.Json;
using Microsoft.Data.Sqlite;
using static AgentFleet.ContextDatabase;

namespace AgentFleet;

/// <summary>The events of the context store: appending, reading, searching and pinning them, and counting the feedback given on them.</summary>
internal sealed class ContextEventStore
{
    private readonly ContextDatabase _database;

    /// <summary>Creates the event store over the shared database.</summary>
    public ContextEventStore(ContextDatabase database)
    {
        _database = database;
    }

    /// <summary>Appends one event to a chat, creating the chat when needed, and returns the event's id. A payload that is already JSON is stored as it is.</summary>
    public long AppendEvent(string contextId, string kind, object? payload, FleetEventAttribution? attribution = null)
    {
        ValidateContextId(contextId);
        string json = payload is JsonElement element ? element.GetRawText() : JsonSerializer.Serialize(payload, JsonOptions);
        FleetEventAttribution who = attribution ?? new FleetEventAttribution();
        lock (_database.WriteLock)
        {
            using SqliteConnection connection = _database.OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            ContextDatabase.EnsureContextRow(transaction, contextId);
            long id = InsertEvent(connection, transaction,
                new EventRow(contextId, kind, DateTimeOffset.UtcNow, json, who.TaskId, who.Actor, who.Agent, who.Node, who.Pinned));
            ContextDatabase.TouchContext(transaction, contextId);
            transaction.Commit();
            return id;
        }
    }

    /// <summary>Returns the newest events of a chat, oldest first.</summary>
    public IReadOnlyList<FleetContextEvent> RecentEvents(string contextId, int limit = 80)
    {
        limit = Math.Clamp(limit, 1, 500);
        List<FleetContextEvent> events = _database.Read(connection => connection.Query("""
            SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
            FROM events WHERE context_id=@context ORDER BY id DESC LIMIT @limit;
            """, ReadEvent, ("@context", contextId), ("@limit", limit)));
        events.Reverse();
        return events;
    }

    /// <summary>Returns the newest events of a chat whose payload contains the text, oldest first.</summary>
    public IReadOnlyList<FleetContextEvent> SearchEvents(string contextId, string query, int limit = 40)
    {
        limit = Math.Clamp(limit, 1, 200);
        List<FleetContextEvent> events = _database.Read(connection => connection.Query("""
            SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
            FROM events
            WHERE context_id=@context AND payload_json LIKE @query ESCAPE '\'
            ORDER BY id DESC LIMIT @limit;
            """, ReadEvent,
            ("@context", contextId), ("@query", $"%{EscapeLike(query)}%"), ("@limit", limit)));
        events.Reverse();
        return events;
    }

    /// <summary>Reads one event of a chat by its id, or null when it is not there.</summary>
    public FleetContextEvent? GetEvent(string contextId, long eventId) => _database.Read(connection => connection.Query("""
        SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
        FROM events WHERE context_id=@context AND id=@id;
        """, ReadEvent, ("@context", contextId), ("@id", eventId)).FirstOrDefault());

    /// <summary>Returns the newest events of the given kinds in a chat, oldest first, optionally only the pinned ones.</summary>
    public IReadOnlyList<FleetContextEvent> EventsOfKinds(string contextId, IReadOnlyCollection<string> kinds, int limit = 40, bool pinnedOnly = false)
    {
        if (kinds.Count == 0)
        {
            return [];
        }

        string[] names = [.. kinds.Select((_, index) => $"@k{index}")];
        string sql = $"""
            SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
            FROM events
            WHERE context_id=@context AND kind IN ({string.Join(',', names)}){(pinnedOnly ? " AND pinned=1" : string.Empty)}
            ORDER BY id DESC LIMIT @limit;
            """;
        var parameters = new List<(string Name, object? Value)>
        {
            ("@context", contextId),
            ("@limit", Math.Clamp(limit, 1, 500)),
        };
        parameters.AddRange(names.Zip(kinds, (name, kind) => (name, (object?)kind)));
        List<FleetContextEvent> events = _database.Read(connection => connection.Query(sql, ReadEvent, [.. parameters]));
        events.Reverse();
        return events;
    }

    /// <summary>Thumbs up and down given in the chats, counted per machine that answered, across every conversation.</summary>
    public IReadOnlyList<FeedbackCount> FeedbackByNode()
    {
        List<(string Node, string? Rating, int Count)> rows = _database.Read(connection => connection.Query("""
            SELECT COALESCE(node, ''), json_extract(payload_json, '$.rating'), COUNT(*)
            FROM events WHERE kind=@kind
            GROUP BY 1, 2;
            """, reader => (Node: reader.GetString(0), Rating: reader.IsDBNull(1) ? null : reader.GetString(1), Count: reader.GetInt32(2)),
            ("@kind", FleetContextEventKind.Feedback)));
        var counts = new Dictionary<string, (int Up, int Down)>(StringComparer.Ordinal);
        foreach ((string node, string? rating, int count) in rows)
        {
            (int up, int down) = counts.GetValueOrDefault(node);
            counts[node] = rating == "up" ? (up + count, down) : rating == "down" ? (up, down + count) : (up, down);
        }

        return [.. counts.Select(pair => new FeedbackCount(pair.Key, pair.Value.Up, pair.Value.Down)).OrderBy(count => count.Node, StringComparer.Ordinal)];
    }

    /// <summary>Every event of a context, oldest first. For compaction and export, not for prompts.</summary>
    public IReadOnlyList<FleetContextEvent> AllEvents(string contextId, long afterEventId = 0, int limit = 20000) => _database.Read(connection => connection.Query("""
        SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
        FROM events WHERE context_id=@context AND id>@after ORDER BY id ASC LIMIT @limit;
        """, ReadEvent,
        ("@context", contextId), ("@after", afterEventId), ("@limit", Math.Clamp(limit, 1, 100000))));

    /// <summary>Pins or unpins one event of a chat. Returns true when the event was found.</summary>
    public bool PinEvent(string contextId, long eventId, bool pinned) => _database.Write(connection => connection.Execute(
        "UPDATE events SET pinned=@pinned WHERE context_id=@context AND id=@id;",
        ("@pinned", pinned ? 1 : 0), ("@context", contextId), ("@id", eventId)) > 0);

    private static FleetContextEvent ReadEvent(SqliteDataReader reader)
    {
        using JsonDocument document = JsonDocument.Parse(reader.GetString(8));
        return new FleetContextEvent(reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6), ParseTime(reader.GetString(7)), document.RootElement.Clone(), reader.GetInt32(9) != 0);
    }

    /// <summary>Inserts one event row inside the caller's transaction and returns its id.</summary>
    internal static long InsertEvent(SqliteConnection connection, SqliteTransaction transaction, EventRow row)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO events(context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned)
            VALUES(@context,@task,@kind,@actor,@agent,@node,@at,@payload,@pinned);
            SELECT last_insert_rowid();
            """;
        command.Parameters.AddWithValue("@context", row.ContextId);
        command.Parameters.AddWithValue("@task", (object?)row.TaskId ?? DBNull.Value);
        command.Parameters.AddWithValue("@kind", row.Kind);
        command.Parameters.AddWithValue("@actor", (object?)row.Actor ?? DBNull.Value);
        command.Parameters.AddWithValue("@agent", (object?)row.Agent ?? DBNull.Value);
        command.Parameters.AddWithValue("@node", (object?)row.Node ?? DBNull.Value);
        command.Parameters.AddWithValue("@at", Format(row.AtUtc));
        command.Parameters.AddWithValue("@payload", row.PayloadJson);
        command.Parameters.AddWithValue("@pinned", row.Pinned ? 1 : 0);
        return (long)command.ExecuteScalar()!;
    }

    /// <summary>One row of the events table, as it is about to be written. Optional fields are NULL unless given.</summary>
    internal sealed record EventRow(
        string ContextId,
        string Kind,
        DateTimeOffset AtUtc,
        string PayloadJson,
        string? TaskId = null,
        string? Actor = null,
        string? Agent = null,
        string? Node = null,
        bool Pinned = false);
}
