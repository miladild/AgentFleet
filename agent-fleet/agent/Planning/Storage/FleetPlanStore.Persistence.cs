using System.Text.Json;

namespace AgentFleet;

/// <summary>Reads and writes a plan's JSON record, and the readable copies kept beside it.</summary>
internal sealed partial class FleetPlanStore
{
    // Each plan file last read, by path, with the write time and size it had. The plan list is asked for every few seconds by the
    // web page and by the long jobs, and plans are never deleted, so reading and parsing every file each time grew with the
    // history, under the lock the running plan's writes wait on. A file whose time or size changed (a save, or an edit made outside
    // the app) is read again. Guarded by the store's lock, like every caller of TryRead.
    private readonly Dictionary<string, (DateTime WrittenUtc, long Length, PlanRecord Plan)> _readCache = new(PathComparison.Comparer);

    // Every stored plan that can be read. The folder is listed as file records, which carry each file's time and size from the
    // listing itself: asking for them file by file cost a call each, so a list of hundreds of plans held the lock for milliseconds.
    private IEnumerable<PlanRecord> StoredPlans() =>
        new DirectoryInfo(_directory).EnumerateFiles("*.json").Select(info => TryRead(info.FullName, info)).OfType<PlanRecord>();

    private PlanRecord? TryRead(string path, FileInfo? listed = null)
    {
        try
        {
            FileInfo info = listed ?? new FileInfo(path);
            if (!info.Exists)
            {
                _readCache.Remove(path);
                return null;
            }

            (DateTime written, long length) = (info.LastWriteTimeUtc, info.Length);
            if (_readCache.TryGetValue(path, out var cached) && cached.WrittenUtc == written && cached.Length == length)
            {
                return cached.Plan;
            }

            PlanRecord? plan = JsonSerializer.Deserialize<PlanRecord>(File.ReadAllText(path), SerializerOptions);
            if (plan is null)
            {
                _readCache.Remove(path);
            }
            else
            {
                _readCache[path] = (written, length, plan);
            }

            return plan;
        }
        catch (Exception exception) when (exception is JsonException or IOException)
        {
            _readCache.Remove(path);
            return null;
        }
    }

    // The plan last read or saved for this path, when the file still has the write time and size it had then; otherwise null.
    private PlanRecord? TryReadCached(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && _readCache.TryGetValue(path, out var cached) &&
            cached.WrittenUtc == info.LastWriteTimeUtc && cached.Length == info.Length
            ? cached.Plan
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
                _readCache[path] = (written.LastWriteTimeUtc, written.Length, plan);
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
        }
        // This also runs on a timer thread, where an exception nothing catches ends the process.
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Writes any readable copy that is still waiting, so the files are complete when the host stops.</summary>
    public void Dispose()
    {
        string[] waiting;
        lock (_copiesLock)
        {
            waiting = [.. _copiesPending.Keys];
        }

        foreach (string id in waiting)
        {
            FlushCopies(id);
        }
    }

    private string PathFor(string id) => Path.Combine(_directory, id + ".json");
}
