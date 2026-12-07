using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AgentFleet;

/// <summary>
/// The SQLite file behind the context store: where it lives, how connections are opened, the write lock that keeps
/// writes from interleaving, the schema, and recovery from a damaged file. The other context classes run their SQL
/// through it and share its small helpers for times, ids and the rows every write touches.
/// </summary>
internal sealed partial class ContextDatabase
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;

    /// <summary>The JSON options used for every payload the context store writes.</summary>
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    /// <summary>
    /// Opens the database in the given folder and creates it when needed. A damaged file is moved aside and a new
    /// one started, so the backend keeps running.
    /// </summary>
    public ContextDatabase(string directory)
    {
        Directory.CreateDirectory(directory);
        DatabasePath = Path.Combine(directory, "fleet-context.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true
        }.ToString();

        try
        {
            Initialize();
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is 11 or 26 && File.Exists(DatabasePath))
        {
            // SQLITE_CORRUPT or SQLITE_NOTADB: the file is damaged (a power cut, a bad disk, something else
            // overwrote it). Keeping the backend up matters more than refusing to start, and the damaged file
            // is kept next to the new one so it can still be inspected or repaired by hand.
            RecoveredFrom = MoveDamagedDatabaseAside();
            Initialize();
        }
    }

    /// <summary>The full path of the SQLite database file.</summary>
    public string DatabasePath { get; }

    /// <summary>Where a damaged database was moved to at startup, or null if it was healthy.</summary>
    public string? RecoveredFrom { get; }

    /// <summary>The lock every writer holds, so writes never interleave.</summary>
    public object WriteLock { get; } = new();

    private string MoveDamagedDatabaseAside()
    {
        SqliteConnection.ClearAllPools();
        string stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string moved = $"{DatabasePath}.damaged-{stamp}";
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            string from = DatabasePath + suffix;
            if (File.Exists(from))
            {
                File.Move(from, moved + suffix, overwrite: true);
            }
        }

        return moved;
    }

    /// <summary>Opens a new connection with the foreign-key, busy-timeout and secure-delete settings applied.</summary>
    public SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        // secure_delete: the record holds file contents the assistant read, so a deleted chat is
        // overwritten in the file instead of lingering in free pages.
        connection.Execute("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000; PRAGMA secure_delete=ON;");
        return connection;
    }

    /// <summary>Runs work on a new connection while holding the write lock, so writes never interleave.</summary>
    public T Write<T>(Func<SqliteConnection, T> work)
    {
        lock (WriteLock)
        {
            using SqliteConnection connection = OpenConnection();
            return work(connection);
        }
    }

    /// <summary>Runs read-only work on a new connection, without the write lock.</summary>
    public T Read<T>(Func<SqliteConnection, T> work)
    {
        using SqliteConnection connection = OpenConnection();
        return work(connection);
    }

    private void Initialize()
    {
        Write(connection => connection.Execute(SchemaBatch(),
            ("@schema", SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))));
    }

    /// <summary>Inserts the chat's row with a default title when it is missing.</summary>
    public static void EnsureContextRow(SqliteTransaction transaction, string contextId)
    {
        transaction.Execute("""
            INSERT INTO contexts(id, title, status, created_utc, updated_utc, messages_json, message_count)
            VALUES(@id, 'Untitled', 'active', @now, @now, '[]', 0)
            ON CONFLICT(id) DO NOTHING;
            """, ("@id", contextId), ("@now", Format(DateTimeOffset.UtcNow)));
    }

    /// <summary>Sets the chat's last-changed time to now.</summary>
    public static void TouchContext(SqliteTransaction transaction, string contextId)
    {
        transaction.Execute("UPDATE contexts SET updated_utc=@updated WHERE id=@id;",
            ("@updated", Format(DateTimeOffset.UtcNow)), ("@id", contextId));
    }

    /// <summary>Escapes the characters a LIKE pattern treats as wildcards, using backslash as the escape.</summary>
    public static string EscapeLike(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    /// <summary>Formats a time the way the database stores it: round-trip UTC.</summary>
    public static string Format(DateTimeOffset value) => value.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Reads a stored time back, treating a value without an offset as UTC.</summary>
    public static DateTimeOffset ParseTime(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);

    /// <summary>Throws when the id is not a valid context id (a GUID).</summary>
    public static void ValidateContextId(string contextId)
    {
        if (!FleetRequestContext.IsValidContextId(contextId))
        {
            throw new ArgumentException("Context id must be a GUID.", nameof(contextId));
        }
    }
}
