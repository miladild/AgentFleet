using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using static AgentFleet.ContextDatabase;
using static AgentFleet.ContextEventStore;

namespace AgentFleet;

/// <summary>The messages of the context store: saving a chat's transcript and journaling its messages, and clearing a chat's messages from the sessions list.</summary>
internal sealed class ContextMessageStore
{
    private readonly ContextDatabase _database;

    /// <summary>Creates the message store over the shared database.</summary>
    public ContextMessageStore(ContextDatabase database)
    {
        _database = database;
    }

    /// <summary>Saves a chat's full message list as its transcript and journals each new or changed message. Returns the chat's session summary.</summary>
    public SessionSummary UpsertMessages(string contextId, string? title, JsonElement messages, string surface = "unknown")
    {
        ValidateContextId(contextId);
        RequireMessageArray(messages);

        lock (_database.WriteLock)
        {
            using SqliteConnection connection = _database.OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            (string resolvedTitle, DateTimeOffset createdAt) = ReadContextHeader(connection, transaction, contextId, title, now);
            WriteTranscript(transaction, new TranscriptWrite(contextId, resolvedTitle, createdAt, now, messages));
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

        lock (_database.WriteLock)
        {
            using SqliteConnection connection = _database.OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            ContextDatabase.EnsureContextRow(transaction, contextId);
            SyncMessages(new JournalBatch(connection, transaction, contextId, surface, now), messages);
            ContextDatabase.TouchContext(transaction, contextId);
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

        return _database.Write(connection => connection.Execute(
            "UPDATE contexts SET messages_json='[]', message_count=0, updated_utc=@now WHERE id=@id;",
            ("@id", contextId),
            ("@now", Format(DateTimeOffset.UtcNow))) > 0);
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
        string resolvedTitle = ContextCatalog.CleanTitle(title);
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

    private static void WriteTranscript(SqliteTransaction transaction, TranscriptWrite write)
    {
        transaction.Execute("""
            INSERT INTO contexts(id, title, status, created_utc, updated_utc, messages_json, message_count)
            VALUES(@id, @title, 'active', @created, @updated, @messages, @count)
            ON CONFLICT(id) DO UPDATE SET
                title=excluded.title,
                status='active',
                updated_utc=excluded.updated_utc,
                messages_json=excluded.messages_json,
                message_count=excluded.message_count;
            """,
            ("@id", write.ContextId),
            ("@title", write.Title),
            ("@created", Format(write.CreatedAt)),
            ("@updated", Format(write.UpdatedAt)),
            ("@messages", write.Messages.GetRawText()),
            ("@count", write.Messages.GetArrayLength()));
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
        string hash = Sha256Hex.Lower(Encoding.UTF8.GetBytes(raw));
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
        return batch.Transaction.Scalar(
            "SELECT content_hash FROM message_index WHERE context_id=@context AND external_id=@external;",
            ("@context", batch.ContextId),
            ("@external", externalId)) as string;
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
        batch.Transaction.Execute("""
            INSERT INTO message_index(context_id, external_id, content_hash, event_id)
            VALUES(@context, @external, @hash, @event)
            ON CONFLICT(context_id, external_id) DO UPDATE SET
                content_hash=excluded.content_hash,
                event_id=excluded.event_id;
            """,
            ("@context", batch.ContextId),
            ("@external", externalId),
            ("@hash", hash),
            ("@event", eventId));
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
