using System.Text.Json;

namespace AgentFleet;

/// <summary>Reads and writes a plan's JSON record, and the readable copies kept beside it.</summary>
internal sealed partial class FleetPlanStore
{
    /// <summary>
    /// How long after its last change the whole record of a done or rejected plan stays in memory. It covers the two weeks the
    /// model checks compare, so they read no file again; an older finished plan is kept as its list summary only.
    /// </summary>
    internal static readonly TimeSpan FinishedPlanMemory = TimeSpan.FromDays(15);

    // What was last read from a plan file: the write time and size it had, the summary the list shows, and the record itself
    // while it is worth keeping (see KeepsRecord).
    private sealed record CachedPlan(DateTime WrittenUtc, long Length, PlanSummary Summary, PlanRecord? Record);

    // Each plan file last read, by path. The plan list is asked for every few seconds by the web page and by the long jobs, and
    // plans are never deleted, so reading and parsing every file each time grew with the history, under the lock the running
    // plan's writes wait on. Keeping every parsed record instead grew the memory with the history (about half a megabyte for a
    // long run), so an old finished plan leaves only its summary. A file whose time or size changed (a save, or an edit made
    // outside the app) is read again. Guarded by the store's lock, like every caller of TryRead.
    private readonly Dictionary<string, CachedPlan> _readCache = new(PathComparison.Comparer);

    // The old finished plans last read one at a time, the newest last. The pages showing such a plan ask for it every few
    // seconds, and parsing its file each time would be done under the lock. Guarded by the store's lock.
    private readonly List<(string Path, DateTime WrittenUtc, long Length, PlanRecord Record)> _recentOld = [];
    private const int RecentOldPlans = 2;

    /// <summary>Called with the path when a list of records is about to read an old plan from its file, so a test can look on.</summary>
    internal Action<string>? ReadingOldPlan { get; set; }

    // An unfinished plan is read by the runner and the approval screens; a recently finished one by the model checks.
    private static bool KeepsRecord(PlanRecord plan) =>
        !PlanStatus.IsFinal(plan.Status) || plan.UpdatedUtc >= DateTimeOffset.UtcNow - FinishedPlanMemory;

    // Every stored plan that can be read. The folder is listed as file records, which carry each file's time and size from the
    // listing itself: asking for them file by file cost a call each, so a list of hundreds of plans held the lock for milliseconds.
    private IEnumerable<(string Path, CachedPlan Plan)> StoredPlans()
    {
        foreach (FileInfo info in new DirectoryInfo(_directory).EnumerateFiles("*.json"))
        {
            if (TryRead(info.FullName, info) is { } plan)
            {
                yield return (info.FullName, plan);
            }
        }
    }

    private CachedPlan? TryRead(string path, FileInfo info)
    {
        try
        {
            if (!info.Exists)
            {
                _readCache.Remove(path);
                return null;
            }

            (DateTime written, long length) = (info.LastWriteTimeUtc, info.Length);
            if (_readCache.TryGetValue(path, out CachedPlan? cached) && cached.WrittenUtc == written && cached.Length == length)
            {
                // A plan that has since grown old lets go of its record.
                return cached.Record is null || KeepsRecord(cached.Record)
                    ? cached
                    : _readCache[path] = cached with { Record = null };
            }

            if (Parse(path) is { } plan)
            {
                return Remember(path, written, length, plan);
            }

            _readCache.Remove(path);
            return null;
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            _readCache.Remove(path);
            return null;
        }
    }

    private static PlanRecord? Parse(string path) =>
        JsonSerializer.Deserialize<PlanRecord>(File.ReadAllText(path), SerializerOptions);

    private CachedPlan Remember(string path, DateTime written, long length, PlanRecord plan) =>
        _readCache[path] = new CachedPlan(written, length, Summarize(plan), KeepsRecord(plan) ? plan : null);

    // The record of a listed plan: the one in memory, or read from its file again for this call without being kept. Called
    // without the store's lock, so the file is opened in a way that leaves a save free to replace it.
    private PlanRecord? RecordOf(string path, CachedPlan plan)
    {
        if (plan.Record is not null)
        {
            return plan.Record;
        }

        ReadingOldPlan?.Invoke(path);
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize<PlanRecord>(file, SerializerOptions);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // One plan by its file: from memory while the file has the write time and size it had then, otherwise parsed.
    private PlanRecord? Read(string path)
    {
        if (TryReadCached(path) is { } cached)
        {
            return cached;
        }

        var info = new FileInfo(path);
        if (!info.Exists)
        {
            return null;
        }

        (DateTime written, long length) = (info.LastWriteTimeUtc, info.Length);
        int held = _recentOld.FindIndex(entry => entry.Path == path);
        if (held >= 0)
        {
            var entry = _recentOld[held];
            _recentOld.RemoveAt(held);
            if (entry.WrittenUtc == written && entry.Length == length)
            {
                _recentOld.Add(entry);
                return entry.Record;
            }
        }

        PlanRecord? plan = Parse(path);
        if (plan is not null && !KeepsRecord(plan))
        {
            if (_recentOld.Count == RecentOldPlans)
            {
                _recentOld.RemoveAt(0);
            }

            _recentOld.Add((path, written, length, plan));
        }

        return plan;
    }

    // The plan last read or saved for this path, when it is still in memory and the file has the write time and size it had
    // then; otherwise null.
    private PlanRecord? TryReadCached(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && _readCache.TryGetValue(path, out CachedPlan? cached) &&
            cached.WrittenUtc == info.LastWriteTimeUtc && cached.Length == info.Length
            ? cached.Record
            : null;
    }

    private void Save(PlanRecord plan)
    {
        string path = PathFor(plan.Id);
        byte[] json = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(plan, SerializerOptions));

        // The plan file is what a restart resumes from, so it must never be half written. It is flushed to the disk before the swap,
        // and a virus scanner holding the file for a moment is waited out rather than stopping a plan in the night.
        AtomicFile.WriteAllBytes(path, json, new AtomicWrite(Flush: true, Retries: 4));

        // The next change to this plan starts from what was just written, so it need not read and parse the file again.
        lock (_lock)
        {
            var written = new FileInfo(path);
            if (written.Exists && written.Length == json.Length)
            {
                Remember(path, written.LastWriteTimeUtc, written.Length, plan);
            }
            else
            {
                _readCache.Remove(path);
            }
        }

        WriteReadableCopies(plan);
    }

    // The plan page of each plan as last written, and when. Guarded by _copiesLock.
    private readonly Dictionary<string, (string Page, bool HasReport, DateTime AtUtc)> _copiesWritten = new(StringComparer.Ordinal);

    // Plans whose newest run-log events are not in the copies yet, each with the timer that writes them. Guarded by _copiesLock.
    private readonly Dictionary<string, (PlanRecord Plan, Timer Timer)> _copiesPending = new(StringComparer.Ordinal);

    // How often in a row the copies of a plan could not be written, and whether the store has stopped. Guarded by _copiesLock.
    private readonly Dictionary<string, int> _copiesFailed = new(StringComparer.Ordinal);
    private bool _copiesStopped;

    // A copy that cannot be written is tried this often: a reader has the file open for a moment only, and a folder in its place stays.
    private const int MaxCopyTries = 10;

    private readonly object _copiesLock = new();

    /// <summary>
    /// How long the readable copies of a plan may lag behind a change that only adds run-log events. Such a change happens many
    /// times a minute during a run, and writing the whole report each time cost more than saving the plan itself. Any other change
    /// (status, steps, title) writes the copies at once, and a copy that is waiting is always written when this time is up.
    /// </summary>
    internal TimeSpan ReadableCopyInterval { get; set; } = TimeSpan.FromSeconds(3);

    // A readable copy next to the data, so a run left going overnight can be read with any text
    // viewer. Best effort: the JSON is the record, this is for people.
    private void WriteReadableCopies(PlanRecord plan)
    {
        lock (_copiesLock)
        {
            // The plan page does not show the run log, so when it reads the same as the last one written, only events were added.
            string page = PlanDocuments.ToMarkdown(plan);
            if (_copiesWritten.TryGetValue(plan.Id, out var last) && last.Page == page && (last.HasReport || plan.Events is not { Count: > 0 }))
            {
                DateTime due = last.AtUtc + ReadableCopyInterval;
                if (DateTime.UtcNow < due)
                {
                    ScheduleCopies(plan, due - DateTime.UtcNow);
                    return;
                }
            }

            WriteCopiesNow(plan, page);
        }
    }

    // Keeps the newest plan for the timer; the first change in a quiet period starts it, later ones only replace the plan.
    private void ScheduleCopies(PlanRecord plan, TimeSpan delay)
    {
        if (_copiesPending.TryGetValue(plan.Id, out var pending))
        {
            _copiesPending[plan.Id] = (plan, pending.Timer);
            return;
        }

        string id = plan.Id;
        _copiesPending[id] = (plan, new Timer(_ => FlushCopies(id), null, delay, Timeout.InfiniteTimeSpan));
    }

    private void FlushCopies(string id)
    {
        lock (_copiesLock)
        {
            if (_copiesPending.Remove(id, out var pending))
            {
                pending.Timer.Dispose();
                WriteCopiesNow(pending.Plan, PlanDocuments.ToMarkdown(pending.Plan));
            }
        }
    }

    private void WriteCopiesNow(PlanRecord plan, string page)
    {
        if (_copiesPending.Remove(plan.Id, out var pending))
        {
            pending.Timer.Dispose();
        }

        _copiesWritten[plan.Id] = (page, plan.Events is { Count: > 0 }, DateTime.UtcNow);
        try
        {
            File.WriteAllText(Path.Combine(_directory, plan.Id + ".md"), page);
            if (plan.Events is { Count: > 0 })
            {
                File.WriteAllText(Path.Combine(_directory, plan.Id + ".report.md"), PlanDocuments.ToReportMarkdown(plan));
            }

            _copiesFailed.Remove(plan.Id);
        }
        // This also runs on a timer thread, where an exception nothing catches ends the process.
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Somebody had the file open. Without another try the end of a run could be missing from its report for good.
            int failures = _copiesFailed[plan.Id] = _copiesFailed.GetValueOrDefault(plan.Id) + 1;
            if (failures < MaxCopyTries && !_copiesStopped)
            {
                ScheduleCopies(plan, ReadableCopyInterval);
            }
        }
    }

    /// <summary>Writes any readable copy that is still waiting, so the files are complete when the host stops.</summary>
    public void Dispose()
    {
        string[] waiting;
        lock (_copiesLock)
        {
            _copiesStopped = true;
            waiting = [.. _copiesPending.Keys];
        }

        foreach (string id in waiting)
        {
            FlushCopies(id);
        }
    }

    private string PathFor(string id) => Path.Combine(_directory, id + ".json");
}
