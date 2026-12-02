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

    /// <summary>
    /// Opens the database in the configured contexts folder and creates it when needed. A damaged file is moved aside
    /// and a new one started, so the backend keeps running. Legacy JSON session files are imported afterwards.
    /// </summary>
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

    /// <summary>The full path of the SQLite database file.</summary>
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
        // secure_delete: the record holds file contents the assistant read, so a deleted chat is
        // overwritten in the file instead of lingering in free pages.
        connection.Execute("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA secure_delete=ON;");
        return connection;
    }

    /// <summary>Runs work on a new connection while holding the write lock, so writes never interleave.</summary>
    private T Write<T>(Func<SqliteConnection, T> work)
    {
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            return work(connection);
        }
    }

    /// <summary>Runs read-only work on a new connection, without the write lock.</summary>
    private T Read<T>(Func<SqliteConnection, T> work)
    {
        using SqliteConnection connection = OpenConnection();
        return work(connection);
    }

    private void Initialize()
    {
        Write(connection => connection.Execute(SchemaBatch(),
            ("@schema", SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }

    /// <summary>
    /// Creates the chat when it is missing and sets its title when a non-blank one is given. Returns the chat's summary.
    /// </summary>
    public FleetContextSummary EnsureContext(string contextId, string? title = null)
    {
        ValidateContextId(contextId);
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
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
    public IReadOnlyList<FleetContextSummary> ListContexts() => Read(connection => connection.Query("""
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

        return Read(connection => connection.Query("""
            SELECT c.id, c.title, c.status, c.created_utc, c.updated_utc, c.message_count,
                   (SELECT COUNT(*) FROM events e WHERE e.context_id = c.id),
                   (SELECT MAX(sequence) FROM checkpoints p WHERE p.context_id = c.id)
            FROM contexts c WHERE c.id = @id;
            """, ReadContextSummary, ("@id", contextId)).FirstOrDefault());
    }

    private static void EnsureContextRow(SqliteTransaction transaction, string contextId)
    {
        transaction.Execute("""
            INSERT INTO contexts(id, title, status, created_utc, updated_utc, messages_json, message_count)
            VALUES(@id, 'Untitled', 'active', @now, @now, '[]', 0)
            ON CONFLICT(id) DO NOTHING;
            """, ("@id", contextId), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    private static void TouchContext(SqliteTransaction transaction, string contextId)
    {
        transaction.Execute("UPDATE contexts SET updated_utc=@updated WHERE id=@id;",
            ("@updated", Format(DateTimeOffset.UtcNow)), ("@id", contextId));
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

/// <summary>The thumbs up and thumbs down count given on the answers one machine produced.</summary>
internal sealed record FeedbackCount(string Node, int Up, int Down);
