using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// The record of the latest environment update, in one atomic JSON file. It is read once when the backend starts and kept in
/// memory after that. A file that cannot be read is an error, as for the training record, so a later write never overwrites it.
/// </summary>
internal sealed class ModelLabRuntimeUpdateStore
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly string _path;
    private readonly object _gate = new();
    private RuntimeUpdateJob? _latest;

    /// <summary>Opens the store at a file path and reads the latest update, if the file holds one.</summary>
    public ModelLabRuntimeUpdateStore(string path)
    {
        _path = path;
        if (File.Exists(path))
        {
            _latest = JsonSerializer.Deserialize<RuntimeUpdateJob>(File.ReadAllText(path, Encoding.UTF8), Options);
        }
    }

    /// <summary>The latest update, or null when none has been made.</summary>
    public RuntimeUpdateJob? Latest
    {
        get
        {
            lock (_gate)
            {
                return _latest;
            }
        }
    }

    /// <summary>Keeps the update as the latest and writes the file.</summary>
    public void Save(RuntimeUpdateJob job)
    {
        lock (_gate)
        {
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(job, Options), new AtomicWrite(Flush: true, Retries: 2));
            _latest = job;
        }
    }
}
