#pragma warning disable MAAI001
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Data.Sqlite;
using static AgentFleet.ContextDatabase;

namespace AgentFleet;

/// <summary>The session side of the context store: reading a chat's session record, listing chats, saving and loading agent sessions, and the one-time import of old session files.</summary>
internal sealed class ContextSessionStore
{
    private readonly ContextDatabase _database;
    private readonly ContextCatalog _catalog;
    private readonly ContextMessageStore _messages;
    private readonly ContextWorkStore _work;
    private readonly string _legacySessionsDirectory;

    /// <summary>Creates the session store over the shared database.</summary>
    public ContextSessionStore(ContextDatabase database, ContextCatalog catalog, ContextMessageStore messages, ContextWorkStore work, string legacySessionsDirectory)
    {
        _database = database;
        _catalog = catalog;
        _messages = messages;
        _work = work;
        _legacySessionsDirectory = legacySessionsDirectory;
    }

    /// <summary>Reads a chat's session record (title, times and messages), or null when the id is not valid or the chat does not exist.</summary>
    public SessionRecord? GetSessionRecord(string contextId)
    {
        if (!FleetRequestContext.IsValidContextId(contextId))
        {
            return null;
        }

        return _database.Read(connection => connection.Query(
            "SELECT id, title, created_utc, updated_utc, messages_json FROM contexts WHERE id=@id;",
            ReadSessionRecord,
            ("@id", contextId)).FirstOrDefault());
    }

    private static SessionRecord ReadSessionRecord(SqliteDataReader reader)
    {
        using JsonDocument document = JsonDocument.Parse(reader.GetString(4));
        return new SessionRecord(
            reader.GetString(0),
            reader.GetString(1),
            ParseTime(reader.GetString(2)),
            ParseTime(reader.GetString(3)),
            document.RootElement.Clone());
    }

    /// <summary>Saves the agent's session state for a chat. For a valid chat id it also makes sure the chat exists and records a checkpoint.</summary>
    public async ValueTask SaveSessionAsync(AIAgent agent, AgentSessionStoreKey key, AgentSession session, CancellationToken cancellationToken = default)
    {
        string sessionStoreId = key.SessionId;
        JsonElement serialized = await agent.SerializeSessionAsync(session, JsonOptions, cancellationToken);
        string agentName = agent.Name ?? agent.GetType().Name;
        _database.Write(connection => connection.Execute("""
            INSERT INTO agent_sessions(agent_name, context_id, state_json, updated_utc)
            VALUES(@agent,@context,@state,@updated)
            ON CONFLICT(agent_name, context_id) DO UPDATE SET state_json=excluded.state_json, updated_utc=excluded.updated_utc;
            """,
            ("@agent", agentName),
            ("@context", sessionStoreId),
            ("@state", serialized.GetRawText()),
            ("@updated", Format(DateTimeOffset.UtcNow))));

        if (FleetRequestContext.IsValidContextId(sessionStoreId))
        {
            _catalog.EnsureContext(sessionStoreId);
            _work.SaveCheckpoint(sessionStoreId, null, "agent-session", new { agent = agentName, serialized });
        }
    }

    /// <summary>Loads the agent's saved session for a chat. A session that was never saved comes back as a fresh one, as the framework's own stores do.</summary>
    public async ValueTask<AgentSession?> GetSessionAsync(AIAgent agent, AgentSessionStoreKey key, CancellationToken cancellationToken = default)
    {
        string sessionStoreId = key.SessionId;
        string agentName = agent.Name ?? agent.GetType().Name;
        string? state = _database.Read(connection => connection.Scalar(
            "SELECT state_json FROM agent_sessions WHERE agent_name=@agent AND context_id=@context;",
            ("@agent", agentName),
            ("@context", sessionStoreId)) as string);

        if (state is null)
        {
            return await agent.CreateSessionAsync(cancellationToken);
        }

        using JsonDocument document = JsonDocument.Parse(state);
        return await agent.DeserializeSessionAsync(document.RootElement, JsonOptions, cancellationToken);
    }

    /// <summary>The chats that have messages, newest first: what the Sessions list shows.</summary>
    public IReadOnlyList<SessionSummary> ListSessions() => _database.Read(connection => connection.Query("""
        SELECT id, title, created_utc, updated_utc, message_count
        FROM contexts WHERE message_count > 0 ORDER BY updated_utc DESC;
        """, reader => new SessionSummary(
            reader.GetString(0), reader.GetString(1), ParseTime(reader.GetString(2)), ParseTime(reader.GetString(3)), reader.GetInt32(4))));

    private bool IsMigrated(string id) => _database.Read(connection => connection.Scalar(
        "SELECT 1 FROM metadata WHERE key=@key;",
        ("@key", "migrated:" + id)) is not null);

    private void MarkMigrated(string id) => _database.Write(connection => connection.Execute(
        "INSERT INTO metadata(key, value) VALUES(@key, @value) ON CONFLICT(key) DO NOTHING;",
        ("@key", "migrated:" + id),
        ("@value", Format(DateTimeOffset.UtcNow))));

    /// <summary>
    /// Imports each old JSON session exactly once. Importing again on every start would overwrite
    /// a chat continued since with the stale file, so a marker records which ones are done. The JSON
    /// files stay where they are as a backup.
    /// </summary>
    internal void MigrateLegacySessions()
    {
        if (!Directory.Exists(_legacySessionsDirectory))
        {
            return;
        }

        foreach (string path in Directory.EnumerateFiles(_legacySessionsDirectory, "*.json"))
        {
            try
            {
                ImportLegacySession(path);
            }
            catch (Exception exception) when (exception is JsonException or IOException or SqliteException)
            {
                // A corrupt legacy file is left in place for manual recovery and does
                // not prevent the durable store from starting.
            }
        }
    }

    private void ImportLegacySession(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        JsonElement root = document.RootElement;
        string? id = root.TryGetProperty("id", out JsonElement idElement) ? idElement.GetString() : null;
        if (!FleetRequestContext.IsValidContextId(id) || !root.TryGetProperty("messages", out JsonElement messages))
        {
            return;
        }

        if (IsMigrated(id!))
        {
            return;
        }

        MarkMigrated(id!);
        if (_catalog.GetContext(id!) is not null)
        {
            // The journal already has this chat (created since the file was written): keep it.
            return;
        }

        string? title = root.TryGetProperty("title", out JsonElement titleElement) ? titleElement.GetString() : null;
        _messages.UpsertMessages(id!, title, messages, "legacy-json");
    }
}
