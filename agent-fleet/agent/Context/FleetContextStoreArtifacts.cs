using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AgentFleet;

// Recorded files: saving each version, listing them, and checking the recorded hashes against the disk.
internal sealed partial class FleetContextStore
{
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
        lock (_writeLock)
        {
            using SqliteConnection connection = OpenConnection();
            using SqliteTransaction transaction = connection.BeginTransaction();
            EnsureContextRow(connection, transaction, draft.ContextId);
            int version = NextArtifactVersion(connection, transaction, draft.ContextId, draft.FullPath);
            long eventId = InsertArtifactEvent(connection, transaction, draft, version);
            InsertArtifactRow(connection, transaction, draft, version, eventId);
            TouchContext(connection, transaction, draft.ContextId);
            transaction.Commit();
            return (version, eventId);
        }
    }

    private static int NextArtifactVersion(SqliteConnection connection, SqliteTransaction transaction, string contextId, string path)
    {
        using SqliteCommand versionCommand = connection.CreateCommand();
        versionCommand.Transaction = transaction;
        versionCommand.CommandText = "SELECT COALESCE(MAX(version), 0) + 1 FROM artifacts WHERE context_id=@context AND path=@path;";
        versionCommand.Parameters.AddWithValue("@context", contextId);
        versionCommand.Parameters.AddWithValue("@path", path);
        return Convert.ToInt32((long)versionCommand.ExecuteScalar()!, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static long InsertArtifactEvent(SqliteConnection connection, SqliteTransaction transaction, ArtifactDraft draft, int version)
    {
        string kind = draft.Exists ? FleetContextEventKind.ArtifactPublished : FleetContextEventKind.ArtifactDiverged;
        string payload = JsonSerializer.Serialize(
            new { artifactId = draft.Id, path = draft.FullPath, sha256 = draft.Sha256, length = draft.Length, exists = draft.Exists, version },
            JsonOptions);
        return InsertEvent(connection, transaction,
            new EventRow(draft.ContextId, kind, draft.RecordedUtc, payload, TaskId: draft.TaskId, Actor: "runner", Agent: "fleet", Pinned: true));
    }

    private static void InsertArtifactRow(SqliteConnection connection, SqliteTransaction transaction, ArtifactDraft draft, int version, long eventId)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO artifacts(id, context_id, task_id, producing_event_id, path, media_type, sha256, length, version, created_utc, metadata_json)
            VALUES(@id,@context,@task,@event,@path,@media,@hash,@length,@version,@created,@metadata);
            """;
        command.Parameters.AddWithValue("@id", draft.Id);
        command.Parameters.AddWithValue("@context", draft.ContextId);
        command.Parameters.AddWithValue("@task", (object?)draft.TaskId ?? DBNull.Value);
        command.Parameters.AddWithValue("@event", eventId);
        command.Parameters.AddWithValue("@path", draft.FullPath);
        command.Parameters.AddWithValue("@media", draft.MediaType);
        command.Parameters.AddWithValue("@hash", (object?)draft.Sha256 ?? DBNull.Value);
        command.Parameters.AddWithValue("@length", (object?)draft.Length ?? DBNull.Value);
        command.Parameters.AddWithValue("@version", version);
        command.Parameters.AddWithValue("@created", Format(draft.RecordedUtc));
        command.Parameters.AddWithValue("@metadata", draft.Metadata is null ? DBNull.Value : JsonSerializer.Serialize(draft.Metadata, JsonOptions));
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<FleetArtifact> ListArtifacts(string contextId, int limit = 100)
    {
        using SqliteConnection connection = OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, context_id, task_id, producing_event_id, path, media_type, sha256, length, version, created_utc, metadata_json
            FROM artifacts WHERE context_id=@context ORDER BY created_utc DESC LIMIT @limit;
            """;
        command.Parameters.AddWithValue("@context", contextId);
        command.Parameters.AddWithValue("@limit", Math.Clamp(limit, 1, 500));
        using SqliteDataReader reader = command.ExecuteReader();
        var artifacts = new List<FleetArtifact>();
        while (reader.Read())
        {
            string path = reader.GetString(4);
            string? recordedHash = reader.IsDBNull(6) ? null : reader.GetString(6);
            bool exists = File.Exists(path);
            string? currentHash = exists ? HashFile(path) : null;
            JsonElement? metadata = null;
            if (!reader.IsDBNull(10))
            {
                using JsonDocument document = JsonDocument.Parse(reader.GetString(10));
                metadata = document.RootElement.Clone();
            }

            artifacts.Add(new FleetArtifact(
                reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3), path, reader.GetString(5), recordedHash,
                reader.IsDBNull(7) ? null : reader.GetInt64(7), reader.GetInt32(8), ParseTime(reader.GetString(9)),
                exists, Matches(exists, recordedHash, currentHash), metadata));
        }

        return artifacts;
    }

    /// <summary>The newest recorded version of each file, checked against the disk. Older versions are history, not drift.</summary>
    public IReadOnlyList<FleetArtifact> LatestArtifacts(string contextId, int limit = 500)
    {
        StringComparer paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return ListArtifacts(contextId, limit)
            .GroupBy(artifact => artifact.Path, paths)
            .Select(group => group.OrderByDescending(artifact => artifact.Version).First())
            .OrderBy(artifact => artifact.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<ArtifactVerification> VerifyArtifacts(string contextId, string? taskId = null)
    {
        return LatestArtifacts(contextId)
            .Where(artifact => taskId is null || artifact.TaskId == taskId)
            .Select(artifact =>
            {
                string? currentHash = artifact.Exists ? HashFile(artifact.Path) : null;
                return new ArtifactVerification(artifact.Id, artifact.Path, artifact.Exists,
                    Matches(artifact.Exists, artifact.Sha256, currentHash),
                    artifact.Sha256, currentHash);
            })
            .ToList();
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
        IReadOnlyList<FleetContextEvent> known = EventsOfKinds(contextId, [FleetContextEventKind.ArtifactDiverged], 500);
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
                AppendEvent(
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

    private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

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
            string hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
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
