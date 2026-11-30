#pragma warning disable MAAI001

using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Data.Sqlite;

namespace AgentFleet;

/// <summary>
/// The durable, application-owned context journal. SQLite is the authority for
/// conversations, observable events, handoffs, artifacts, checkpoints, and the
/// framework's provider-specific AgentSession state.
/// </summary>
internal sealed partial class FleetContextStore : AgentSessionStore
{
    private const int SchemaVersion = 1;
    private readonly string _databasePath;
    private readonly string _connectionString;
    private readonly string _legacySessionsDirectory;
    private readonly object _writeLock = new();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    public FleetContextStore(IConfiguration configuration)
    {
        string directory = configuration["FLEET_CONTEXTS_DIR"]
            ?? Path.Combine(AppContext.BaseDirectory, "contexts");
        Directory.CreateDirectory(directory);
        _databasePath = Path.Combine(directory, "fleet-context.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true
        }.ToString();
        _legacySessionsDirectory = configuration["FLEET_SESSIONS_DIR"]
            ?? Path.Combine(AppContext.BaseDirectory, "sessions");

        try
        {
            Initialize();
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 11 or 26 && File.Exists(_databasePath))
        {
            // SQLITE_CORRUPT or SQLITE_NOTADB: the file is damaged (a power cut, a bad disk, something else
            // overwrote it). Keeping the backend up matters more than refusing to start, and the damaged file
            // is kept next to the new one so it can still be inspected or repaired by hand.
            RecoveredFrom = MoveDamagedDatabaseAside();
            Initialize();
        }

        MigrateLegacySessions();
    }

    internal string DatabasePath => _databasePath;

    /// <summary>Where a damaged database was moved to at startup, or null if it was healthy.</summary>
    internal string? RecoveredFrom { get; }

    private string MoveDamagedDatabaseAside()
    {
        SqliteConnection.ClearAllPools();
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string moved = $"{_databasePath}.damaged-{stamp}";
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            string from = _databasePath + suffix;
            if (File.Exists(from))
            {
                File.Move(from, moved + suffix, overwrite: true);
            }
        }

        return moved;
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        // secure_delete: the record holds file contents the assistant read, so a deleted chat is
        // overwritten in the file instead of lingering in free pages.
        command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA secure_delete=ON;";
        command.ExecuteNonQuery();
        return connection;
    }

    private void Initialize()
    {
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = SchemaBatch();
            command.Parameters.AddWithValue("@schema", SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }
    }

    public FleetContextSummary EnsureContext(string contextId, string? title = null)
    {
        ValidateContextId(contextId);
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            using (SqliteCommand command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO contexts(id, title, status, created_utc, updated_utc, messages_json, message_count)
                    VALUES(@id, @title, 'active', @now, @now, '[]', 0)
                    ON CONFLICT(id) DO UPDATE SET
                        title=CASE WHEN @replaceTitle = 1 THEN excluded.title ELSE contexts.title END,
                        updated_utc=excluded.updated_utc;
                    """;
                command.Parameters.AddWithValue("@id", contextId);
                command.Parameters.AddWithValue("@title", CleanTitle(title));
                command.Parameters.AddWithValue("@replaceTitle", string.IsNullOrWhiteSpace(title) ? 0 : 1);
                command.Parameters.AddWithValue("@now", Format(now));
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            return GetContext(contextId)!;
        }
    }

    public IReadOnlyList<FleetContextSummary> ListContexts()
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.id, c.title, c.status, c.created_utc, c.updated_utc, c.message_count,
                   (SELECT COUNT(*) FROM events e WHERE e.context_id = c.id),
                   (SELECT MAX(sequence) FROM checkpoints p WHERE p.context_id = c.id)
            FROM contexts c
            ORDER BY c.updated_utc DESC;
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        var contexts = new List<FleetContextSummary>();
        while (reader.Read())
        {
            contexts.Add(ReadContextSummary(reader));
        }

        return contexts;
    }

    public FleetContextSummary? GetContext(string contextId)
    {
        if (!FleetRequestContext.IsValidContextId(contextId))
        {
            return null;
        }

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.id, c.title, c.status, c.created_utc, c.updated_utc, c.message_count,
                   (SELECT COUNT(*) FROM events e WHERE e.context_id = c.id),
                   (SELECT MAX(sequence) FROM checkpoints p WHERE p.context_id = c.id)
            FROM contexts c WHERE c.id = @id;
            """;
        command.Parameters.AddWithValue("@id", contextId);
        using SqliteDataReader reader = command.ExecuteReader();
        return reader.Read() ? ReadContextSummary(reader) : null;
    }

    private static void EnsureContextRow(SqliteConnection connection, SqliteTransaction transaction, string contextId)
    {
        string now = Format(DateTimeOffset.UtcNow);
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO contexts(id, title, status, created_utc, updated_utc, messages_json, message_count)
            VALUES(@id, 'Untitled', 'active', @now, @now, '[]', 0)
            ON CONFLICT(id) DO NOTHING;
            """;
        command.Parameters.AddWithValue("@id", contextId);
        command.Parameters.AddWithValue("@now", now);
        command.ExecuteNonQuery();
    }

    private static void TouchContext(SqliteConnection connection, SqliteTransaction transaction, string contextId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE contexts SET updated_utc=@updated WHERE id=@id;";
        command.Parameters.AddWithValue("@updated", Format(DateTimeOffset.UtcNow));
        command.Parameters.AddWithValue("@id", contextId);
        command.ExecuteNonQuery();
    }

    private static string CleanTitle(string? title)
    {
        string cleaned = string.IsNullOrWhiteSpace(title) ? "Untitled" : title.Trim().ReplaceLineEndings(" ");
        return cleaned.Length <= 200 ? cleaned : cleaned[..200];
    }

    private static string EscapeLike(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, DateTime WrittenUtc, string Hash)> HashCache =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static string Format(DateTimeOffset value) => value.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTime(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);

    private static void ValidateContextId(string contextId)
    {
        if (!FleetRequestContext.IsValidContextId(contextId))
        {
            throw new ArgumentException("Context id must be a GUID.", nameof(contextId));
        }
    }
}

internal sealed record FeedbackCount(string Node, int Up, int Down);
