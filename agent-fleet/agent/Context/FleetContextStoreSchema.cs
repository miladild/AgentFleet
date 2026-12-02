namespace AgentFleet;

/// <summary>
/// Holds the context database schema as SQL literals grouped by the tables they create, sent on every start. The
/// blank lines between the groups sit inside the literals, so the joined batch keeps a readable layout.
/// </summary>
internal sealed partial class FleetContextStore
{
    /// <summary>
    /// The whole schema batch sent on every start. The blank lines between the groups live inside the
    /// literals, so the joined batch keeps the same layout as the groups in the source.
    /// </summary>
    private static string SchemaBatch() =>
        StorageSettingsSql() + CoreTablesSql() + EventTablesSql() + ArtifactAndHandoffTablesSql()
        + CheckpointAndSessionTablesSql() + SchemaVersionSql();

    /// <summary>Storage settings applied on every start.</summary>
    private static string StorageSettingsSql() => """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;

                """;

    /// <summary>The metadata, conversation and task tables.</summary>
    private static string CoreTablesSql() => """

                CREATE TABLE IF NOT EXISTS metadata (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS contexts (
                    id TEXT PRIMARY KEY,
                    title TEXT NOT NULL,
                    status TEXT NOT NULL DEFAULT 'active',
                    created_utc TEXT NOT NULL,
                    updated_utc TEXT NOT NULL,
                    messages_json TEXT NOT NULL DEFAULT '[]',
                    message_count INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS tasks (
                    id TEXT PRIMARY KEY,
                    context_id TEXT NOT NULL REFERENCES contexts(id) ON DELETE CASCADE,
                    kind TEXT NOT NULL,
                    parent_task_id TEXT NULL,
                    status TEXT NOT NULL,
                    title TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    updated_utc TEXT NOT NULL
                );

                """;

    /// <summary>The event journal and the message index that points into it.</summary>
    private static string EventTablesSql() => """

                CREATE TABLE IF NOT EXISTS events (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    context_id TEXT NOT NULL REFERENCES contexts(id) ON DELETE CASCADE,
                    task_id TEXT NULL,
                    kind TEXT NOT NULL,
                    actor TEXT NULL,
                    agent TEXT NULL,
                    node TEXT NULL,
                    at_utc TEXT NOT NULL,
                    payload_json TEXT NOT NULL,
                    pinned INTEGER NOT NULL DEFAULT 0
                );
                CREATE INDEX IF NOT EXISTS ix_events_context_id ON events(context_id, id);
                CREATE INDEX IF NOT EXISTS ix_events_task_id ON events(task_id, id);

                CREATE TABLE IF NOT EXISTS message_index (
                    context_id TEXT NOT NULL REFERENCES contexts(id) ON DELETE CASCADE,
                    external_id TEXT NOT NULL,
                    content_hash TEXT NOT NULL,
                    event_id INTEGER NOT NULL REFERENCES events(id) ON DELETE CASCADE,
                    PRIMARY KEY(context_id, external_id)
                );

                """;

    /// <summary>Artifacts and handoffs, with their indexes.</summary>
    private static string ArtifactAndHandoffTablesSql() => """

                CREATE TABLE IF NOT EXISTS artifacts (
                    id TEXT PRIMARY KEY,
                    context_id TEXT NOT NULL REFERENCES contexts(id) ON DELETE CASCADE,
                    task_id TEXT NULL,
                    producing_event_id INTEGER NULL,
                    path TEXT NOT NULL,
                    media_type TEXT NOT NULL,
                    sha256 TEXT NULL,
                    length INTEGER NULL,
                    version INTEGER NOT NULL,
                    created_utc TEXT NOT NULL,
                    metadata_json TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_artifacts_context_id ON artifacts(context_id, created_utc);

                CREATE TABLE IF NOT EXISTS handoffs (
                    id TEXT PRIMARY KEY,
                    context_id TEXT NOT NULL REFERENCES contexts(id) ON DELETE CASCADE,
                    task_id TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    envelope_json TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_handoffs_context_task ON handoffs(context_id, task_id, created_utc);

                """;

    /// <summary>Checkpoints, summaries and the framework's agent sessions.</summary>
    private static string CheckpointAndSessionTablesSql() => """

                CREATE TABLE IF NOT EXISTS checkpoints (
                    id TEXT PRIMARY KEY,
                    context_id TEXT NOT NULL REFERENCES contexts(id) ON DELETE CASCADE,
                    task_id TEXT NULL,
                    sequence INTEGER NOT NULL,
                    kind TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    state_json TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_checkpoints_context ON checkpoints(context_id, sequence DESC);

                CREATE TABLE IF NOT EXISTS summaries (
                    id TEXT PRIMARY KEY,
                    context_id TEXT NOT NULL REFERENCES contexts(id) ON DELETE CASCADE,
                    start_sequence INTEGER NOT NULL,
                    end_sequence INTEGER NOT NULL,
                    version INTEGER NOT NULL,
                    created_utc TEXT NOT NULL,
                    text TEXT NOT NULL,
                    source_event_ids_json TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_summaries_context ON summaries(context_id, end_sequence DESC);

                CREATE TABLE IF NOT EXISTS agent_sessions (
                    agent_name TEXT NOT NULL,
                    context_id TEXT NOT NULL,
                    state_json TEXT NOT NULL,
                    updated_utc TEXT NOT NULL,
                    PRIMARY KEY(agent_name, context_id)
                );

                """;

    /// <summary>Records the schema version this build expects.</summary>
    private static string SchemaVersionSql() => """

                INSERT INTO metadata(key, value) VALUES('schema_version', @schema)
                ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                """;
}
