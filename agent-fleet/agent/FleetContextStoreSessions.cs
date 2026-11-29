#pragma warning disable MAAI001
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Data.Sqlite;

namespace AgentFleet;

// Reading a chat's session record, listing chats, saving, loading and deleting agent sessions, and the one-time import of old session files.
internal sealed partial class FleetContextStore
{
    public SessionRecord? GetSessionRecord(string contextId)
    {
        if (!FleetRequestContext.IsValidContextId(contextId))
        {
            return null;
        }

        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT id, title, created_utc, updated_utc, messages_json FROM contexts WHERE id=@id;";
        command.Parameters.AddWithValue("@id", contextId);
        using SqliteDataReader reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        using JsonDocument document = JsonDocument.Parse(reader.GetString(4));
        return new SessionRecord(
            reader.GetString(0),
            reader.GetString(1),
            ParseTime(reader.GetString(2)),
            ParseTime(reader.GetString(3)),
            document.RootElement.Clone());
    }

    public override async ValueTask SaveSessionAsync(AIAgent agent, AgentSessionStoreKey key, AgentSession session, CancellationToken cancellationToken = default)
    {
        string sessionStoreId = key.SessionId;
        JsonElement serialized = await agent.SerializeSessionAsync(session, JsonOptions, cancellationToken);
        string agentName = agent.Name ?? agent.GetType().Name;
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO agent_sessions(agent_name, context_id, state_json, updated_utc)
                VALUES(@agent,@context,@state,@updated)
                ON CONFLICT(agent_name, context_id) DO UPDATE SET state_json=excluded.state_json, updated_utc=excluded.updated_utc;
                """;
            command.Parameters.AddWithValue("@agent", agentName);
            command.Parameters.AddWithValue("@context", sessionStoreId);
            command.Parameters.AddWithValue("@state", serialized.GetRawText());
            command.Parameters.AddWithValue("@updated", Format(DateTimeOffset.UtcNow));
            command.ExecuteNonQuery();
        }

        if (FleetRequestContext.IsValidContextId(sessionStoreId))
        {
            EnsureContext(sessionStoreId);
            SaveCheckpoint(sessionStoreId, null, "agent-session", new { agent = agentName, serialized });
        }
    }

    // Like the framework's own stores, a session that was never saved comes back as a fresh one.
    public override async ValueTask<AgentSession?> GetSessionAsync(AIAgent agent, AgentSessionStoreKey key, CancellationToken cancellationToken = default)
    {
        string sessionStoreId = key.SessionId;
        string agentName = agent.Name ?? agent.GetType().Name;
        string? state;
        using (SqliteConnection connection = OpenConnection())
        using (SqliteCommand command = connection.CreateCommand())
        {
            command.CommandText = "SELECT state_json FROM agent_sessions WHERE agent_name=@agent AND context_id=@context;";
            command.Parameters.AddWithValue("@agent", agentName);
            command.Parameters.AddWithValue("@context", sessionStoreId);
            state = command.ExecuteScalar() as string;
        }

        if (state is null)
        {
            return await agent.CreateSessionAsync(cancellationToken);
        }

        using JsonDocument document = JsonDocument.Parse(state);
        return await agent.DeserializeSessionAsync(document.RootElement, JsonOptions, cancellationToken);
    }

    public ValueTask DeleteSessionAsync(AIAgent agent, string sessionStoreId, CancellationToken cancellationToken = default)
    {
        string agentName = agent.Name ?? agent.GetType().Name;
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "DELETE FROM agent_sessions WHERE agent_name=@agent AND context_id=@context;";
            command.Parameters.AddWithValue("@agent", agentName);
            command.Parameters.AddWithValue("@context", sessionStoreId);
            command.ExecuteNonQuery();
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>The chats that have messages, newest first: what the Sessions list shows.</summary>
    public IReadOnlyList<SessionSummary> ListSessions()
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, title, created_utc, updated_utc, message_count
            FROM contexts WHERE message_count > 0 ORDER BY updated_utc DESC;
            """;
        using SqliteDataReader reader = command.ExecuteReader();
        var sessions = new List<SessionSummary>();
        while (reader.Read())
        {
            sessions.Add(new SessionSummary(
                reader.GetString(0), reader.GetString(1), ParseTime(reader.GetString(2)), ParseTime(reader.GetString(3)), reader.GetInt32(4)));
        }

        return sessions;
    }

    private bool IsMigrated(string id)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM metadata WHERE key=@key;";
        command.Parameters.AddWithValue("@key", "migrated:" + id);
        return command.ExecuteScalar() is not null;
    }

    private void MarkMigrated(string id)
    {
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "INSERT INTO metadata(key, value) VALUES(@key, @value) ON CONFLICT(key) DO NOTHING;";
            command.Parameters.AddWithValue("@key", "migrated:" + id);
            command.Parameters.AddWithValue("@value", Format(DateTimeOffset.UtcNow));
            command.ExecuteNonQuery();
        }
    }

    // Each old JSON session is imported exactly once. Importing again on every start would overwrite
    // a chat continued since with the stale file, so a marker records which ones are done. The JSON
    // files stay where they are as a backup.
    private void MigrateLegacySessions()
    {
        if (!Directory.Exists(_legacySessionsDirectory))
        {
            return;
        }

        foreach (string path in Directory.EnumerateFiles(_legacySessionsDirectory, "*.json"))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
                JsonElement root = document.RootElement;
                string? id = root.TryGetProperty("id", out JsonElement idElement) ? idElement.GetString() : null;
                if (!FleetRequestContext.IsValidContextId(id) || !root.TryGetProperty("messages", out JsonElement messages))
                {
                    continue;
                }

                if (IsMigrated(id!))
                {
                    continue;
                }

                MarkMigrated(id!);
                if (GetContext(id!) is not null)
                {
                    // The journal already has this chat (created since the file was written): keep it.
                    continue;
                }

                string? title = root.TryGetProperty("title", out JsonElement titleElement) ? titleElement.GetString() : null;
                UpsertMessages(id!, title, messages, "legacy-json");
            }
            catch (Exception exception) when (exception is JsonException or IOException or SqliteException)
            {
                // A corrupt legacy file is left in place for manual recovery and does
                // not prevent the durable store from starting.
            }
        }
    }
}
