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

    private PlanRecord? TryRead(string path)
    {
        try
        {
            var info = new FileInfo(path);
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

    private void Save(PlanRecord plan)
    {
        string path = PathFor(plan.Id);
        byte[] json = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(plan, SerializerOptions));

        // The plan file is what a restart resumes from, so it must never be half written. It is flushed to the disk before the swap,
        // and a virus scanner holding the file for a moment is waited out rather than stopping a plan in the night.
        AtomicFile.WriteAllBytes(path, json, new AtomicWrite(Flush: true, Retries: 4));

        WriteReadableCopies(plan);
    }

    // A readable copy next to the data, so a run left going overnight can be read with any text
    // viewer. Best effort: the JSON is the record, this is for people.
    private void WriteReadableCopies(PlanRecord plan)
    {
        try
        {
            File.WriteAllText(Path.Combine(_directory, plan.Id + ".md"), PlanDocuments.ToMarkdown(plan));
            if (plan.Events is { Count: > 0 })
            {
                File.WriteAllText(Path.Combine(_directory, plan.Id + ".report.md"), PlanDocuments.ToReportMarkdown(plan));
            }
        }
        catch (IOException)
        {
        }
    }

    private string PathFor(string id) => Path.Combine(_directory, id + ".json");
}
