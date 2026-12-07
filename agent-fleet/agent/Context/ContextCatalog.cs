using Microsoft.Data.Sqlite;
using static AgentFleet.ContextDatabase;

namespace AgentFleet;

/// <summary>The chats themselves: creating one, reading its summary and listing them all.</summary>
internal sealed class ContextCatalog
{
    private readonly ContextDatabase _database;

    /// <summary>Creates the catalog over the shared database.</summary>
    public ContextCatalog(ContextDatabase database) => _database = database;

    /// <summary>
    /// Creates the chat when it is missing and sets its title when a non-blank one is given. Returns the chat's summary.
    /// </summary>
    public FleetContextSummary EnsureContext(string contextId, string? title = null)
    {
        ValidateContextId(contextId);
        lock (_database.WriteLock)
        {
            using SqliteConnection connection = _database.OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            transaction.Execute("""
                INSERT INTO contexts(id, title, status, created_utc, updated_utc, messages_json, message_count)
                VALUES(@id, @title, 'active', @now, @now, '[]', 0)
                ON CONFLICT(id) DO UPDATE SET
                    title=CASE WHEN @replaceTitle = 1 THEN excluded.title ELSE contexts.title END,
                    updated_utc=excluded.updated_utc;
                """,
                ("@id", contextId),
                ("@title", CleanTitle(title)),
                ("@replaceTitle", string.IsNullOrWhiteSpace(title) ? 0 : 1),
                ("@now", Format(now)));
            transaction.Commit();
            return GetContext(contextId)!;
        }
    }

    /// <summary>Lists every chat with its size and counts, the most recently active first.</summary>
    public IReadOnlyList<FleetContextSummary> ListContexts() => _database.Read(connection => connection.Query("""
        SELECT c.id, c.title, c.status, c.created_utc, c.updated_utc, c.message_count,
               (SELECT COUNT(*) FROM events e WHERE e.context_id = c.id),
               (SELECT MAX(sequence) FROM checkpoints p WHERE p.context_id = c.id)
        FROM contexts c
        ORDER BY c.updated_utc DESC;
        """, ReadContextSummary));

    /// <summary>Reads one chat's summary, or null when the id is not a valid context id or the chat does not exist.</summary>
    public FleetContextSummary? GetContext(string contextId)
    {
        if (!FleetRequestContext.IsValidContextId(contextId))
        {
            return null;
        }

        return _database.Read(connection => connection.Query("""
            SELECT c.id, c.title, c.status, c.created_utc, c.updated_utc, c.message_count,
                   (SELECT COUNT(*) FROM events e WHERE e.context_id = c.id),
                   (SELECT MAX(sequence) FROM checkpoints p WHERE p.context_id = c.id)
            FROM contexts c WHERE c.id = @id;
            """, ReadContextSummary, ("@id", contextId)).FirstOrDefault());
    }

    /// <summary>A chat's stored title, trimmed to one line of at most 200 characters, or "Untitled".</summary>
    public static string CleanTitle(string? title)
    {
        string cleaned = string.IsNullOrWhiteSpace(title) ? "Untitled" : title.Trim().ReplaceLineEndings(" ");
        return cleaned.Length <= 200 ? cleaned : cleaned[..200];
    }

    /// <summary>Reads one chat summary row in the column order the summary queries select.</summary>
    public static FleetContextSummary ReadContextSummary(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), ParseTime(reader.GetString(3)), ParseTime(reader.GetString(4)),
        reader.GetInt32(5), reader.GetInt32(6), reader.IsDBNull(7) ? null : reader.GetInt64(7));
}
