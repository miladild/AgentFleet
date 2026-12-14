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
            return [.. Read().OrderByDescending(job => job.CreatedUtc)];
        }
    }

    /// <summary>The job with the given id, or null.</summary>
    public ModelLabTrainingJob? Find(string id)
    {
        lock (_gate)
        {
            return Read().FirstOrDefault(job => string.Equals(job.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>Adds a job or replaces the one with its id, then writes the file.</summary>
    public void Save(ModelLabTrainingJob job)
    {
        lock (_gate)
        {
            List<ModelLabTrainingJob> all = Read();
            all.RemoveAll(existing => string.Equals(existing.Id, job.Id, StringComparison.Ordinal));
            all.Add(job);
            Write(all);
        }
    }

    /// <summary>Removes the job with the given id. Returns false when there was none.</summary>
    public bool Remove(string id)
    {
        lock (_gate)
        {
            List<ModelLabTrainingJob> all = Read();
            if (all.RemoveAll(job => string.Equals(job.Id, id, StringComparison.Ordinal)) == 0) return false;
            Write(all);
            return true;
        }
    }

    private List<ModelLabTrainingJob> Read()
    {
        if (!File.Exists(_path)) return [];
        ModelLabTrainingFile? file = JsonSerializer.Deserialize<ModelLabTrainingFile>(File.ReadAllText(_path, Encoding.UTF8), Options);
        return file?.Jobs ?? [];
    }

    private void Write(List<ModelLabTrainingJob> jobs) =>
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(new ModelLabTrainingFile { Jobs = jobs }, Options), new AtomicWrite(Flush: true, Retries: 2));
}
