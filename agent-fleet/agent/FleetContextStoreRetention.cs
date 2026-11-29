using Microsoft.Data.Sqlite;

namespace AgentFleet;

// Deleting and trimming old contexts, and compacting the database file and the storage figures.
internal sealed partial class FleetContextStore
{
    public bool DeleteContext(string contextId)
    {
        if (!FleetRequestContext.IsValidContextId(contextId))
        {
            return false;
        }

        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM contexts WHERE id=@id; DELETE FROM agent_sessions WHERE context_id=@id;";
            command.Parameters.AddWithValue("@id", contextId);
            bool deleted = command.ExecuteNonQuery() > 0;
            FlushDeletes(connection);
            return deleted;
        }
    }

    // secure_delete zeroes what was deleted, but the pages as they were before still sit in the write-ahead
    // log until it is checkpointed. Checkpointing and truncating it makes a delete a real one. Best effort:
    // a reader in the middle of a long query can hold it back, and the next delete tries again.
    private static void FlushDeletes(SqliteConnection connection)
    {
        try
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            command.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
        }
    }

    public FleetContextStorage Storage()
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT (SELECT COUNT(*) FROM contexts),
                   (SELECT COUNT(*) FROM contexts WHERE message_count > 0),
                   (SELECT COUNT(*) FROM events),
                   (SELECT MIN(updated_utc) FROM contexts);
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        reader.Read();
        return new FleetContextStorage(
            FileLength(_databasePath) + FileLength(_databasePath + "-wal"),
            reader.GetInt32(0),
            reader.GetInt32(1),
            reader.GetInt64(2),
            reader.IsDBNull(3) ? null : ParseTime(reader.GetString(3)));
    }

    private static long FileLength(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    /// <summary>Contexts in which nothing has happened since <paramref name="cutoff"/>, oldest first.</summary>
    public IReadOnlyList<FleetContextSummary> ContextsIdleSince(DateTimeOffset cutoff)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.id, c.title, c.status, c.created_utc, c.updated_utc, c.message_count,
                   (SELECT COUNT(*) FROM events e WHERE e.context_id = c.id),
                   (SELECT MAX(sequence) FROM checkpoints p WHERE p.context_id = c.id)
            FROM contexts c
            WHERE c.updated_utc < @cutoff
            ORDER BY c.updated_utc ASC;
            """;
        command.Parameters.AddWithValue("@cutoff", Format(cutoff));
        using SqliteDataReader reader = command.ExecuteReader();
        var contexts = new List<FleetContextSummary>();
        while (reader.Read())
        {
            contexts.Add(ReadContextSummary(reader));
        }

        return contexts;
    }

    /// <summary>Deletes several contexts, and everything recorded under them, in one transaction.</summary>
    public int DeleteContexts(IReadOnlyCollection<string> contextIds)
    {
        int deleted = 0;
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            foreach (string contextId in contextIds.Where(FleetRequestContext.IsValidContextId))
            {
                using SqliteCommand command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM agent_sessions WHERE context_id=@id; DELETE FROM contexts WHERE id=@id;";
                command.Parameters.AddWithValue("@id", contextId);
                deleted += command.ExecuteNonQuery() > 0 ? 1 : 0;
            }

            transaction.Commit();
            FlushDeletes(connection);
        }

        return deleted;
    }

    /// <summary>
    /// Keeps the newest <paramref name="keepPerContext"/> delivered context blocks of each context and deletes the
    /// older ones. There is one per model call, each up to a few thousand characters, and they are only a copy
    /// of what a model was handed, kept so recent behaviour can be inspected. A pinned one is kept.
    /// </summary>
    public int TrimDeliveries(int keepPerContext)
    {
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM events WHERE id IN (
                    SELECT id FROM (
                        SELECT id, ROW_NUMBER() OVER (PARTITION BY context_id ORDER BY id DESC) AS newest
                        FROM events WHERE kind = @kind AND pinned = 0)
                    WHERE newest > @keep);
                """;
            command.Parameters.AddWithValue("@kind", FleetContextEventKind.ContextAssembled);
            command.Parameters.AddWithValue("@keep", Math.Max(1, keepPerContext));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Hands the space of deleted records back to the disk (the file does not shrink by itself). Rewrites the
    /// whole file, so it runs after a cleanup, never on a request.
    /// </summary>
    public void Shrink()
    {
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";
            command.ExecuteNonQuery();
        }
    }
}
