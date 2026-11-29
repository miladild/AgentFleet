using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AgentFleet;

// Saving a chat's messages to its transcript and journal, and clearing a chat from the sessions list.
internal sealed partial class FleetContextStore
{
    public SessionSummary UpsertMessages(string contextId, string? title, JsonElement messages, string surface = "unknown")
    {
        ValidateContextId(contextId);
        if (messages.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("Messages must be a JSON array.", nameof(messages));
        }

        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            string resolvedTitle = CleanTitle(title);
            DateTimeOffset createdAt = now;

            using (SqliteCommand read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "SELECT created_utc, title FROM contexts WHERE id=@id;";
                read.Parameters.AddWithValue("@id", contextId);
                using SqliteDataReader reader = read.ExecuteReader();
                if (reader.Read())
                {
                    createdAt = ParseTime(reader.GetString(0));
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        resolvedTitle = reader.GetString(1);
                    }
                }
            }

            using (SqliteCommand upsert = connection.CreateCommand())
            {
                upsert.Transaction = transaction;
                upsert.CommandText = """
                    INSERT INTO contexts(id, title, status, created_utc, updated_utc, messages_json, message_count)
                    VALUES(@id, @title, 'active', @created, @updated, @messages, @count)
                    ON CONFLICT(id) DO UPDATE SET
                        title=excluded.title,
                        status='active',
                        updated_utc=excluded.updated_utc,
                        messages_json=excluded.messages_json,
                        message_count=excluded.message_count;
                    """;
                upsert.Parameters.AddWithValue("@id", contextId);
                upsert.Parameters.AddWithValue("@title", resolvedTitle);
                upsert.Parameters.AddWithValue("@created", Format(createdAt));
                upsert.Parameters.AddWithValue("@updated", Format(now));
                upsert.Parameters.AddWithValue("@messages", messages.GetRawText());
                upsert.Parameters.AddWithValue("@count", messages.GetArrayLength());
                upsert.ExecuteNonQuery();
            }

            int index = 0;
            foreach (JsonElement message in messages.EnumerateArray())
            {
                SyncMessage(connection, transaction, contextId, message, index++, surface, now);
            }

            transaction.Commit();
            return new SessionSummary(contextId, resolvedTitle, createdAt, now, messages.GetArrayLength());
        }
    }

    /// <summary>
    /// Records a client's messages in the journal, each once (by id and content), without replacing the
    /// visible transcript. For a surface that joins a conversation with a transcript of its own that must
    /// not take the conversation over (VS Code's model picker sends its own prompt scaffolding).
    /// </summary>
    public void JournalMessages(string contextId, JsonElement messages, string surface = "unknown")
    {
        ValidateContextId(contextId);
        if (messages.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("Messages must be a JSON array.", nameof(messages));
        }

        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            EnsureContextRow(connection, transaction, contextId);
            int index = 0;
            foreach (JsonElement message in messages.EnumerateArray())
            {
                SyncMessage(connection, transaction, contextId, message, index++, surface, now);
            }

            TouchContext(connection, transaction, contextId);
            transaction.Commit();
        }
    }

    private static void SyncMessage(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string contextId,
        JsonElement message,
        int index,
        string surface,
        DateTimeOffset now)
    {
        string raw = message.GetRawText();
        string hash = Sha256(Encoding.UTF8.GetBytes(raw));
        string role = message.ValueKind == JsonValueKind.Object &&
                      message.TryGetProperty("role", out JsonElement roleElement) &&
                      roleElement.ValueKind == JsonValueKind.String
            ? roleElement.GetString() ?? "unknown"
            : "unknown";
        string externalId = message.ValueKind == JsonValueKind.Object &&
                            message.TryGetProperty("id", out JsonElement idElement) &&
                            idElement.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(idElement.GetString())
            ? idElement.GetString()!
            : $"{role}:{index}:{hash}";

        string? oldHash = null;
        using (SqliteCommand existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = "SELECT content_hash FROM message_index WHERE context_id=@context AND external_id=@external;";
            existing.Parameters.AddWithValue("@context", contextId);
            existing.Parameters.AddWithValue("@external", externalId);
            oldHash = existing.ExecuteScalar() as string;
        }

        if (oldHash == hash)
        {
            return;
        }

        string kind = oldHash is null
            ? role == "tool" ? FleetContextEventKind.ToolResult : FleetContextEventKind.Message
            : FleetContextEventKind.MessageUpdated;
        // The visible transcript (messages_json) keeps a message whole so a chat can be resumed exactly;
        // the event copy shortens very long strings (an attached image is megabytes of base64) so the
        // journal stays small and readable.
        string payload = JsonSerializer.Serialize(new
        {
            surface,
            externalId,
            role,
            message = ContextText.ShortenLongStrings(JsonDocument.Parse(raw).RootElement)
        }, JsonOptions);
        long eventId = InsertEvent(connection, transaction, contextId, null, kind, role, null, null, now, payload, pinned: role == "system");

        using SqliteCommand indexCommand = connection.CreateCommand();
        indexCommand.Transaction = transaction;
        indexCommand.CommandText = """
            INSERT INTO message_index(context_id, external_id, content_hash, event_id)
            VALUES(@context, @external, @hash, @event)
            ON CONFLICT(context_id, external_id) DO UPDATE SET
                content_hash=excluded.content_hash,
                event_id=excluded.event_id;
            """;
        indexCommand.Parameters.AddWithValue("@context", contextId);
        indexCommand.Parameters.AddWithValue("@external", externalId);
        indexCommand.Parameters.AddWithValue("@hash", hash);
        indexCommand.Parameters.AddWithValue("@event", eventId);
        indexCommand.ExecuteNonQuery();

        if (message.ValueKind == JsonValueKind.Object &&
            message.TryGetProperty("toolCalls", out JsonElement calls) &&
            calls.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement call in calls.EnumerateArray())
            {
                InsertEvent(connection, transaction, contextId, null, FleetContextEventKind.ToolCall,
                    "assistant", null, null, now, call.GetRawText(), pinned: false);
            }
        }
    }

    /// <summary>Removes a chat from the sessions list without touching the record behind it (plans, handoffs, files).</summary>
    public bool ClearMessages(string contextId)
    {
        if (!FleetRequestContext.IsValidContextId(contextId))
        {
            return false;
        }

        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "UPDATE contexts SET messages_json='[]', message_count=0, updated_utc=@now WHERE id=@id;";
            command.Parameters.AddWithValue("@id", contextId);
            command.Parameters.AddWithValue("@now", Format(DateTimeOffset.UtcNow));
            return command.ExecuteNonQuery() > 0;
        }
    }
}
