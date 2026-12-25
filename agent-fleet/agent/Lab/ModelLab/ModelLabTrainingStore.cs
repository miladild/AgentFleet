using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The lab's record of training jobs: one atomic JSON file. A file that cannot be read is an error, not an empty list, so a
/// later write never overwrites records it could not read.
/// </summary>
internal sealed class ModelLabTrainingStore
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly string _path;
    private readonly object _gate = new();
    // The jobs as last read from or written to the file. Null until the first read; a failed write clears it so the next read starts over from the file.
    private List<ModelLabTrainingJob>? _cache;
    // The jobs whose end could not be written. They are laid over what the file says until a write works.
    private readonly Dictionary<string, ModelLabTrainingJob> _unwritten = new(StringComparer.Ordinal);

    /// <summary>Opens the store at a file path. The file and its folder are created on the first save.</summary>
    public ModelLabTrainingStore(string path)
    {
        _path = path;
    }

    /// <summary>Every job, newest first.</summary>
    public IReadOnlyList<ModelLabTrainingJob> List()
    {
        lock (_gate)
        {
            return [.. Cached().OrderByDescending(job => job.CreatedUtc)];
        }
    }

    /// <summary>The job with the given id, or null.</summary>
    public ModelLabTrainingJob? Find(string id)
    {
        lock (_gate)
        {
            return Cached().FirstOrDefault(job => string.Equals(job.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>Adds a job or replaces the one with its id, then writes the file.</summary>
    public void Save(ModelLabTrainingJob job)
    {
        lock (_gate)
        {
            List<ModelLabTrainingJob> all = [.. Cached()];
            all.RemoveAll(existing => string.Equals(existing.Id, job.Id, StringComparison.Ordinal));
            all.Add(job);
            Write(all);
        }
    }

    /// <summary>Keeps a job that could not be written as it is now, in memory. The next write that works puts it in the file too.</summary>
    public void Keep(ModelLabTrainingJob job)
    {
        lock (_gate)
        {
            _unwritten[job.Id] = job;
            _cache = null;
        }
    }

    /// <summary>Removes the job with the given id. Returns false when there was none.</summary>
    public bool Remove(string id)
    {
        lock (_gate)
        {
            List<ModelLabTrainingJob> all = [.. Cached()];
            if (all.RemoveAll(job => string.Equals(job.Id, id, StringComparison.Ordinal)) == 0) return false;
            Write(all);
            return true;
        }
    }

    // The file is read and parsed only when the cache is empty; every write replaces the cache with what it wrote.
    private List<ModelLabTrainingJob> Cached() =>
        _cache ??= [.. Read().Where(job => !_unwritten.ContainsKey(job.Id)), .. _unwritten.Values];

    private List<ModelLabTrainingJob> Read()
    {
        if (!File.Exists(_path)) return [];
        ModelLabTrainingFile? file = JsonSerializer.Deserialize<ModelLabTrainingFile>(File.ReadAllText(_path, Encoding.UTF8), Options);
        return file?.Jobs ?? [];
    }

    private void Write(List<ModelLabTrainingJob> jobs)
    {
        try
        {
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(new ModelLabTrainingFile { Jobs = jobs }, Options), new AtomicWrite(Flush: true, Retries: 2));
            _cache = jobs;
            _unwritten.Clear();
        }
        catch
        {
            _cache = null;
            throw;
        }
    }
}
