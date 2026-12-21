using System.Text.Json;
using Microsoft.Data.Sqlite;
using static AgentFleet.ContextDatabase;
using static AgentFleet.ContextEventStore;

namespace AgentFleet;

/// <summary>The recorded files of the context store: saving each version, listing them, and checking the recorded hashes against the disk.</summary>
internal sealed class ContextArtifactStore
{
    private readonly ContextDatabase _database;
    private readonly ContextEventStore _events;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, DateTime WrittenUtc, string Hash)> HashCache =
        new(PathComparison.Comparer);

    /// <summary>Creates the artifact store over the shared database.</summary>
    public ContextArtifactStore(ContextDatabase database, ContextEventStore events)
    {
        _database = database;
        _events = events;
    }

    /// <summary>
    /// Saves a new version of a file as it is on disk now, with its hash and size, and writes the matching event.
    /// A file that is missing is recorded as absent, so a later check can report it.
    /// </summary>
    public FleetArtifact RecordArtifact(string contextId, string? taskId, string path, string mediaType = "text/plain", object? metadata = null)
    {
        ValidateContextId(contextId);
        string fullPath = Path.GetFullPath(path);
        bool exists = File.Exists(fullPath);
        string? hash = exists ? HashFile(fullPath) : null;
        long? length = exists ? new FileInfo(fullPath).Length : null;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var draft = new ArtifactDraft(Guid.NewGuid().ToString("N"), contextId, taskId, fullPath, mediaType, hash, length, exists, now, metadata);
        (int version, long eventId) = SaveArtifactVersion(draft);

        JsonElement? metadataElement = metadata is null ? null : JsonSerializer.SerializeToElement(metadata, JsonOptions);
        return new FleetArtifact(draft.Id, contextId, taskId, eventId, fullPath, mediaType, hash, length, version, now,
            exists, MatchesRecordedHash: true, metadataElement);
    }

    // The version number, its event and the artifact row are written together, so a version never exists without its event.
    private (int Version, long EventId) SaveArtifactVersion(ArtifactDraft draft)
    {
        lock (_database.WriteLock)
        {
            using SqliteConnection connection = _database.OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            ContextDatabase.EnsureContextRow(transaction, draft.ContextId);
            int version = NextArtifactVersion(transaction, draft.ContextId, draft.FullPath);
            long eventId = InsertArtifactEvent(connection, transaction, draft, version);
            InsertArtifactRow(transaction, draft, version, eventId);
            ContextDatabase.TouchContext(transaction, draft.ContextId);
            transaction.Commit();
            return (version, eventId);
        }
    }

    private static int NextArtifactVersion(SqliteTransaction transaction, string contextId, string path) =>
        Convert.ToInt32((long)transaction.Scalar(
            "SELECT COALESCE(MAX(version), 0) + 1 FROM artifacts WHERE context_id=@context AND path=@path;",
            ("@context", contextId), ("@path", path))!, System.Globalization.CultureInfo.InvariantCulture);

    private static long InsertArtifactEvent(SqliteConnection connection, SqliteTransaction transaction, ArtifactDraft draft, int version)
    {
        string kind = draft.Exists ? FleetContextEventKind.ArtifactPublished : FleetContextEventKind.ArtifactDiverged;
        string payload = JsonSerializer.Serialize(
            new { artifactId = draft.Id, path = draft.FullPath, sha256 = draft.Sha256, length = draft.Length, exists = draft.Exists, version },
            JsonOptions);
        return InsertEvent(connection, transaction,
            new EventRow(draft.ContextId, kind, draft.RecordedUtc, payload, TaskId: draft.TaskId, Actor: "runner", Agent: "fleet", Pinned: true));
    }

    private static void InsertArtifactRow(SqliteTransaction transaction, ArtifactDraft draft, int version, long eventId)
    {
        transaction.Execute("""
            INSERT INTO artifacts(id, context_id, task_id, producing_event_id, path, media_type, sha256, length, version, created_utc, metadata_json)
            VALUES(@id,@context,@task,@event,@path,@media,@hash,@length,@version,@created,@metadata);
            """,
            ("@id", draft.Id),
            ("@context", draft.ContextId),
            ("@task", (object?)draft.TaskId ?? DBNull.Value),
            ("@event", eventId),
            ("@path", draft.FullPath),
            ("@media", draft.MediaType),
            ("@hash", (object?)draft.Sha256 ?? DBNull.Value),
            ("@length", (object?)draft.Length ?? DBNull.Value),
            ("@version", version),
            ("@created", Format(draft.RecordedUtc)),
            ("@metadata", draft.Metadata is null ? (object)DBNull.Value : JsonSerializer.Serialize(draft.Metadata, JsonOptions)));
    }

    /// <summary>Lists the recorded versions of a chat's files, newest first, each checked against the disk as it is read.</summary>
    public IReadOnlyList<FleetArtifact> ListArtifacts(string contextId, int limit = 100) => [.. ReadRows(contextId, limit).Select(CheckOnDisk)];

    // The newest recorded rows of a chat, not yet compared with the disk.
    private List<ArtifactRow> ReadRows(string contextId, int limit) => _database.Read(connection => connection.Query("""
        SELECT id, context_id, task_id, producing_event_id, path, media_type, sha256, length, version, created_utc, metadata_json
        FROM artifacts WHERE context_id=@context ORDER BY created_utc DESC LIMIT @limit;
        """, ReadRow, ("@context", contextId), ("@limit", Math.Clamp(limit, 1, 500))));

    private static ArtifactRow ReadRow(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetInt64(3), reader.GetString(4), reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetInt64(7), reader.GetInt32(8),
        reader.GetString(9), reader.IsDBNull(10) ? null : reader.GetString(10));

    // Says whether the row's file exists now and whether it still matches the hash recorded for it.
    private static FleetArtifact CheckOnDisk(ArtifactRow row)
    {
        bool exists = File.Exists(row.Path);
        string? currentHash = exists ? HashFile(row.Path) : null;
        JsonElement? metadata = null;
        if (row.MetadataJson is not null)
        {
            using JsonDocument document = JsonDocument.Parse(row.MetadataJson);
            metadata = document.RootElement.Clone();
        }

        return new FleetArtifact(
            row.Id, row.ContextId, row.TaskId, row.ProducingEventId, row.Path, row.MediaType, row.Sha256, row.Length, row.Version,
            ParseTime(row.CreatedUtc), exists, Matches(exists, row.Sha256, currentHash), metadata);
    }

    /// <summary>
    /// The newest recorded version of each file, checked against the disk. Older versions are history, not drift, so they are
    /// dropped before the disk is looked at. <paramref name="limit"/> counts recorded versions; <paramref name="maxFiles"/>
    /// keeps only the first files in path order, and the others are not checked.
    /// </summary>
    public IReadOnlyList<FleetArtifact> LatestArtifacts(string contextId, int limit = 500, int maxFiles = int.MaxValue)
    {
        return [.. ReadRows(contextId, limit)
            .GroupBy(row => row.Path, PathComparison.Comparer)
            .Select(group => group.MaxBy(row => row.Version)!)
            .OrderBy(row => row.Path, StringComparer.OrdinalIgnoreCase)
            .Take(maxFiles)
            .Select(CheckOnDisk)];
    }

    // One row of the artifacts table as stored.
    private sealed record ArtifactRow(string Id, string ContextId, string? TaskId, long? ProducingEventId, string Path, string MediaType,
        string? Sha256, long? Length, int Version, string CreatedUtc, string? MetadataJson);

    /// <summary>Checks the newest version of each recorded file, optionally only for one task, and reports whether each still matches the disk.</summary>
    public IReadOnlyList<ArtifactVerification> VerifyArtifacts(string contextId, string? taskId = null)
    {
        return [.. LatestArtifacts(contextId)
            .Where(artifact => taskId is null || artifact.TaskId == taskId)
            .Select(artifact =>
            {
                string? currentHash = artifact.Exists ? HashFile(artifact.Path) : null;
                return new ArtifactVerification(artifact.Id, artifact.Path, artifact.Exists,
                    Matches(artifact.Exists, artifact.Sha256, currentHash),
                    artifact.Sha256, currentHash);
            })];
    }

    /// <summary>
    /// Compares the newest recorded version of every file with what is on disk now. A file that changed or
    /// vanished is reported (all of them, every time) and noted in the journal once per distinct state, so
    /// the next agent is told the record no longer matches instead of assuming it does.
    /// </summary>
    public IReadOnlyList<ArtifactVerification> RecordArtifactDivergences(string contextId, string? taskId = null)
    {
        IEnumerable<FleetArtifact> latest = LatestArtifacts(contextId);

        var diverged = new List<ArtifactVerification>();
        IReadOnlyList<FleetContextEvent> known = _events.EventsOfKinds(contextId, [FleetContextEventKind.ArtifactDiverged], 500);
        foreach (FleetArtifact artifact in latest)
        {
            if (artifact.Exists && artifact.MatchesRecordedHash)
            {
                continue;
            }

            string? currentHash = artifact.Exists ? HashFile(artifact.Path) : null;
            diverged.Add(new ArtifactVerification(artifact.Id, artifact.Path, artifact.Exists, false, artifact.Sha256, currentHash));

            bool alreadyNoted = known.Any(e =>
                ContextText.String(e.Payload, "artifactId") == artifact.Id &&
                ContextText.String(e.Payload, "currentSha256") == currentHash);
            if (!alreadyNoted)
            {
                _events.AppendEvent(
                    contextId,
                    FleetContextEventKind.ArtifactDiverged,
                    new
                    {
                        artifactId = artifact.Id,
                        path = artifact.Path,
                        recordedSha256 = artifact.Sha256,
                        currentSha256 = currentHash,
                        exists = artifact.Exists,
                        sha256 = currentHash
                    },
                    new FleetEventAttribution(taskId, Actor: "runner", Agent: "fleet", Pinned: true));
            }
        }

        return diverged;
    }

    // A file is "the same" when it exists and matches what was recorded. A file recorded as absent is the
    // same while it stays absent. A file that exists but cannot be read right now (another program holds it
    // open) is given the benefit of the doubt: an unreadable file is not evidence that it changed.
    private static bool Matches(bool exists, string? recordedHash, string? currentHash) =>
        recordedHash is null
            ? !exists
            : exists && (currentHash is null || string.Equals(recordedHash, currentHash, StringComparison.OrdinalIgnoreCase));

    // Streams the file instead of loading it (a step can name a large file), and remembers the answer while
    // the file's size and time are unchanged, because the inspection view asks every few seconds. A file
    // written in the last couple of seconds is never served from the cache: two quick writes can share a timestamp.
    private static string? HashFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                return null;
            }

            bool settled = DateTime.UtcNow - info.LastWriteTimeUtc > TimeSpan.FromSeconds(2);
            if (settled && HashCache.TryGetValue(path, out var cached) && cached.Length == info.Length && cached.WrittenUtc == info.LastWriteTimeUtc)
            {
                return cached.Hash;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            string hash = Sha256Hex.Lower(stream);
            if (settled)
            {
                if (HashCache.Count > 5000)
                {
                    HashCache.Clear();
                }

                HashCache[path] = (info.Length, info.LastWriteTimeUtc, hash);
            }

            return hash;
        }
        catch (Exception exception) when (FileErrors.IsExpected(exception))
        {
            return null;
        }
    }

    /// <summary>A file version about to be recorded: the file as found on disk and the caller's description of it.</summary>
    private sealed record ArtifactDraft(
        string Id,
        string ContextId,
        string? TaskId,
        string FullPath,
        string MediaType,
        string? Sha256,
        long? Length,
        bool Exists,
        DateTimeOffset RecordedUtc,
        object? Metadata);
}
