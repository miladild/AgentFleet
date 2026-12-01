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
        RequireMessageArray(messages);

        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            (string resolvedTitle, DateTimeOffset createdAt) = ReadContextHeader(connection, transaction, contextId, title, now);
            WriteTranscript(connection, transaction, new TranscriptWrite(contextId, resolvedTitle, createdAt, now, messages));
            SyncMessages(new JournalBatch(connection, transaction, contextId, surface, now), messages);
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
        RequireMessageArray(messages);

        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            EnsureContextRow(connection, transaction, contextId);
            SyncMessages(new JournalBatch(connection, transaction, contextId, surface, now), messages);
            TouchContext(connection, transaction, contextId);
            transaction.Commit();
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

    private static void RequireMessageArray(JsonElement messages)
    {
        if (messages.ValueKind != JsonValueKind.Array)
        {
            throw new ArgumentException("Messages must be a JSON array.", nameof(messages));
        }
    }

    // A chat keeps the creation time it was first saved with. An update without a title keeps the stored one.
    private static (string Title, DateTimeOffset CreatedAt) ReadContextHeader(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string contextId,
        string? title,
        DateTimeOffset now)
    {
        string resolvedTitle = CleanTitle(title);
        using SqliteCommand read = connection.CreateCommand();
        read.Transaction = transaction;
        read.CommandText = "SELECT created_utc, title FROM contexts WHERE id=@id;";
        read.Parameters.AddWithValue("@id", contextId);
        using SqliteDataReader reader = read.ExecuteReader();
        if (!reader.Read())
        {
            return (resolvedTitle, now);
        }

        if (string.IsNullOrWhiteSpace(title))
        {
            resolvedTitle = reader.GetString(1);
        }

        return (resolvedTitle, ParseTime(reader.GetString(0)));
    }

    private static void WriteTranscript(SqliteConnection connection, SqliteTransaction transaction, TranscriptWrite write)
    {
        using SqliteCommand upsert = connection.CreateCommand();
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
        upsert.Parameters.AddWithValue("@id", write.ContextId);
        upsert.Parameters.AddWithValue("@title", write.Title);
        upsert.Parameters.AddWithValue("@created", Format(write.CreatedAt));
        upsert.Parameters.AddWithValue("@updated", Format(write.UpdatedAt));
        upsert.Parameters.AddWithValue("@messages", write.Messages.GetRawText());
        upsert.Parameters.AddWithValue("@count", write.Messages.GetArrayLength());
        upsert.ExecuteNonQuery();
    }

    private static void SyncMessages(JournalBatch batch, JsonElement messages)
    {
        int index = 0;
        foreach (JsonElement message in messages.EnumerateArray())
        {
            SyncMessage(batch, message, index++);
        }
    }

    private static void SyncMessage(JournalBatch batch, JsonElement message, int index)
    {
        string raw = message.GetRawText();
        string hash = Sha256(Encoding.UTF8.GetBytes(raw));
        string role = MessageRole(message);
        string externalId = MessageExternalId(message, role, index, hash);

        string? oldHash = ReadStoredHash(batch, externalId);
        if (oldHash == hash)
        {
            return;
        }

        long eventId = InsertMessageEvent(batch, externalId, role, raw, MessageEventKind(oldHash, role));
        UpsertMessageIndex(batch, externalId, hash, eventId);
        InsertToolCallEvents(batch, message);
    }

    private static string MessageRole(JsonElement message) =>
        message.ValueKind == JsonValueKind.Object &&
        message.TryGetProperty("role", out JsonElement roleElement) &&
        roleElement.ValueKind == JsonValueKind.String
            ? roleElement.GetString() ?? "unknown"
            : "unknown";

    // A message's own id when it has one; otherwise a key from its position and content.
    private static string MessageExternalId(JsonElement message, string role, int index, string hash) =>
        message.ValueKind == JsonValueKind.Object &&
        message.TryGetProperty("id", out JsonElement idElement) &&
        idElement.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(idElement.GetString())
            ? idElement.GetString()!
            : $"{role}:{index}:{hash}";

    private static string? ReadStoredHash(JournalBatch batch, string externalId)
    {
        using SqliteCommand existing = batch.Connection.CreateCommand();
        existing.Transaction = batch.Transaction;
        existing.CommandText = "SELECT content_hash FROM message_index WHERE context_id=@context AND external_id=@external;";
        existing.Parameters.AddWithValue("@context", batch.ContextId);
        existing.Parameters.AddWithValue("@external", externalId);
        return existing.ExecuteScalar() as string;
    }

    private static string MessageEventKind(string? oldHash, string role) =>
        oldHash is null
            ? role == "tool" ? FleetContextEventKind.ToolResult : FleetContextEventKind.Message
            : FleetContextEventKind.MessageUpdated;

    private static long InsertMessageEvent(JournalBatch batch, string externalId, string role, string raw, string kind)
    {
        // The visible transcript (messages_json) keeps a message whole so a chat can be resumed exactly;
        // the event copy shortens very long strings (an attached image is megabytes of base64) so the
        // journal stays small and readable.
        string payload = JsonSerializer.Serialize(new
        {
            surface = batch.Surface,
            externalId,
            role,
            message = ContextText.ShortenLongStrings(JsonDocument.Parse(raw).RootElement)
        }, JsonOptions);
        return InsertEvent(batch.Connection, batch.Transaction,
            new EventRow(batch.ContextId, kind, batch.Now, payload, Actor: role, Pinned: role == "system"));
    }

    private static void UpsertMessageIndex(JournalBatch batch, string externalId, string hash, long eventId)
    {
        using SqliteCommand indexCommand = batch.Connection.CreateCommand();
        indexCommand.Transaction = batch.Transaction;
        indexCommand.CommandText = """
            INSERT INTO message_index(context_id, external_id, content_hash, event_id)
            VALUES(@context, @external, @hash, @event)
            ON CONFLICT(context_id, external_id) DO UPDATE SET
                content_hash=excluded.content_hash,
                event_id=excluded.event_id;
            """;
        indexCommand.Parameters.AddWithValue("@context", batch.ContextId);
        indexCommand.Parameters.AddWithValue("@external", externalId);
        indexCommand.Parameters.AddWithValue("@hash", hash);
        indexCommand.Parameters.AddWithValue("@event", eventId);
        indexCommand.ExecuteNonQuery();
    }

    private static void InsertToolCallEvents(JournalBatch batch, JsonElement message)
    {
        if (message.ValueKind == JsonValueKind.Object &&
            message.TryGetProperty("toolCalls", out JsonElement calls) &&
            calls.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement call in calls.EnumerateArray())
            {
                InsertEvent(batch.Connection, batch.Transaction,
                    new EventRow(batch.ContextId, FleetContextEventKind.ToolCall, batch.Now, call.GetRawText(), Actor: "assistant"));
            }
        }
    }

    /// <summary>The chat a batch of message writes belongs to, with the one connection, transaction and time they share.</summary>
    private sealed record JournalBatch(SqliteConnection Connection, SqliteTransaction Transaction, string ContextId, string Surface, DateTimeOffset Now);

    /// <summary>The transcript row of a chat, as it is written.</summary>
    private sealed record TranscriptWrite(string ContextId, string Title, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, JsonElement Messages);
}
