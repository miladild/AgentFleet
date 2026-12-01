using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AgentFleet;

// Appending, reading, searching and pinning a context's events, and counting the feedback given on them.
internal sealed partial class FleetContextStore
{
    public long AppendEvent(
        string contextId,
        string kind,
        object? payload,
        string? taskId = null,
        string? actor = null,
        string? agent = null,
        string? node = null,
        bool pinned = false)
    {
        ValidateContextId(contextId);
        string json = payload is JsonElement element ? element.GetRawText() : JsonSerializer.Serialize(payload, JsonOptions);
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            EnsureContextRow(connection, transaction, contextId);
            long id = InsertEvent(connection, transaction,
                new EventRow(contextId, kind, DateTimeOffset.UtcNow, json, taskId, actor, agent, node, pinned));
            TouchContext(connection, transaction, contextId);
            transaction.Commit();
            return id;
        }
    }

    public IReadOnlyList<FleetContextEvent> RecentEvents(string contextId, int limit = 80)
    {
        limit = Math.Clamp(limit, 1, 500);
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
            FROM events WHERE context_id=@context ORDER BY id DESC LIMIT @limit;
            """;
        command.Parameters.AddWithValue("@context", contextId);
        command.Parameters.AddWithValue("@limit", limit);
        using SqliteDataReader reader = command.ExecuteReader();
        var events = new List<FleetContextEvent>();
        while (reader.Read())
        {
            events.Add(ReadEvent(reader));
        }

        events.Reverse();
        return events;
    }

    public IReadOnlyList<FleetContextEvent> SearchEvents(string contextId, string query, int limit = 40)
    {
        limit = Math.Clamp(limit, 1, 200);
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
            FROM events
            WHERE context_id=@context AND payload_json LIKE @query ESCAPE '\'
            ORDER BY id DESC LIMIT @limit;
            """;
        command.Parameters.AddWithValue("@context", contextId);
        command.Parameters.AddWithValue("@query", $"%{EscapeLike(query)}%");
        command.Parameters.AddWithValue("@limit", limit);
        using SqliteDataReader reader = command.ExecuteReader();
        var events = new List<FleetContextEvent>();
        while (reader.Read())
        {
            events.Add(ReadEvent(reader));
        }

        events.Reverse();
        return events;
    }

    public FleetContextEvent? GetEvent(string contextId, long eventId)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
            FROM events WHERE context_id=@context AND id=@id;
            """;
        command.Parameters.AddWithValue("@context", contextId);
        command.Parameters.AddWithValue("@id", eventId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadEvent(reader) : null;
    }

    public IReadOnlyList<FleetContextEvent> EventsOfKinds(string contextId, IReadOnlyCollection<string> kinds, int limit = 40, bool pinnedOnly = false)
    {
        if (kinds.Count == 0)
        {
            return [];
        }

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        string[] names = kinds.Select((_, index) => $"@k{index}").ToArray();
        command.CommandText = $"""
            SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
            FROM events
            WHERE context_id=@context AND kind IN ({string.Join(',', names)}){(pinnedOnly ? " AND pinned=1" : string.Empty)}
            ORDER BY id DESC LIMIT @limit;
            """;
        command.Parameters.AddWithValue("@context", contextId);
        command.Parameters.AddWithValue("@limit", Math.Clamp(limit, 1, 500));
        int index = 0;
        foreach (string kind in kinds)
        {
            command.Parameters.AddWithValue(names[index++], kind);
        }

        using SqliteDataReader reader = command.ExecuteReader();
        var events = new List<FleetContextEvent>();
        while (reader.Read())
        {
            events.Add(ReadEvent(reader));
        }

        events.Reverse();
        return events;
    }

    /// <summary>Thumbs up and down given in the chats, counted per machine that answered, across every conversation.</summary>
    public IReadOnlyList<FeedbackCount> FeedbackByNode()
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(node, ''), json_extract(payload_json, '$.rating'), COUNT(*)
            FROM events WHERE kind=@kind
            GROUP BY 1, 2;
            """;
        command.Parameters.AddWithValue("@kind", FleetContextEventKind.Feedback);
        using SqliteDataReader reader = command.ExecuteReader();
        var counts = new Dictionary<string, (int Up, int Down)>(StringComparer.Ordinal);
        while (reader.Read())
        {
            string node = reader.GetString(0);
            string? rating = reader.IsDBNull(1) ? null : reader.GetString(1);
            int count = reader.GetInt32(2);
            (int up, int down) = counts.GetValueOrDefault(node);
            counts[node] = rating == "up" ? (up + count, down) : rating == "down" ? (up, down + count) : (up, down);
        }

        return counts.Select(pair => new FeedbackCount(pair.Key, pair.Value.Up, pair.Value.Down)).OrderBy(count => count.Node, StringComparer.Ordinal).ToList();
    }

    /// <summary>Every event of a context, oldest first. For compaction and export, not for prompts.</summary>
    public IReadOnlyList<FleetContextEvent> AllEvents(string contextId, long afterEventId = 0, int limit = 20000)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, context_id, task_id, kind, actor, agent, node, at_utc, payload_json, pinned
            FROM events WHERE context_id=@context AND id>@after ORDER BY id ASC LIMIT @limit;
            """;
        command.Parameters.AddWithValue("@context", contextId);
        command.Parameters.AddWithValue("@after", afterEventId);
        command.Parameters.AddWithValue("@limit", Math.Clamp(limit, 1, 100000));
        using SqliteDataReader reader = command.ExecuteReader();
        var events = new List<FleetContextEvent>();
        while (reader.Read())
        {
            events.Add(ReadEvent(reader));
        }

        return events;
    }

    public bool PinEvent(string contextId, long eventId, bool pinned)
    {
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE events SET pinned=@pinned WHERE context_id=@context AND id=@id;";
            command.Parameters.AddWithValue("@pinned", pinned ? 1 : 0);
            command.Parameters.AddWithValue("@context", contextId);
            command.Parameters.AddWithValue("@id", eventId);
            return command.ExecuteNonQuery() > 0;
        }
    }

    private static FleetContextEvent ReadEvent(SqliteDataReader reader)
    {
        using JsonDocument document = JsonDocument.Parse(reader.GetString(8));
        return new FleetContextEvent(reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6), ParseTime(reader.GetString(7)), document.RootElement.Clone(), reader.GetInt32(9) != 0);
    }

    private static long InsertEvent(SqliteConnection connection, SqliteTransaction transaction, EventRow row)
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
    private sealed record EventRow(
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
