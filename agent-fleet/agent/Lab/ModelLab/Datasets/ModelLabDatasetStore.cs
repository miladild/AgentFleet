using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentFleet;

/// <summary>The index file of the saved datasets: one JSON document with the list of records.</summary>
internal sealed class ModelLabDatasetIndex
{
    /// <summary>Every dataset saved and not yet deleted.</summary>
    public List<ModelLabDatasetRecord> Datasets { get; set; } = [];
}

/// <summary>
/// Keeps the saved datasets: an index file with one record per dataset, and one JSONL file per dataset in the lab's dataset folder.
/// The file name is the server-generated id, never the dataset's name, so a name can never become a path.
/// </summary>
internal sealed class ModelLabDatasetStore
{
    private static readonly Regex SafeId = new(@"^[0-9a-f]{32}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly string _indexPath;
    private readonly string _folder;
    private readonly object _gate = new();

    /// <summary>Opens the store. The index and the folder are created on the first save.</summary>
    public ModelLabDatasetStore(string indexPath, string folder)
    {
        _indexPath = indexPath;
        _folder = folder;
    }

    /// <summary>Every saved dataset, newest first.</summary>
    public IReadOnlyList<ModelLabDatasetRecord> List()
    {
        lock (_gate)
        {
            return [.. ReadIndex().Datasets.OrderByDescending(dataset => dataset.CreatedUtc)];
        }
    }

    /// <summary>The dataset with the given id, or null.</summary>
    public ModelLabDatasetRecord? Find(string id)
    {
        lock (_gate)
        {
            return ReadIndex().Datasets.FirstOrDefault(dataset => string.Equals(dataset.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>The absolute path of a dataset's JSONL file, or null when no dataset has the id. For the training job.</summary>
    public string? FilePathOf(string id)
    {
        if (!IsSafeId(id) || Find(id) is null)
        {
            return null;
        }

        return Path.GetFullPath(Path.Combine(_folder, id + ".jsonl"));
    }

    /// <summary>Writes the dataset's file, then adds its record to the index.</summary>
    public void Add(ModelLabDatasetRecord record, string jsonl)
    {
        if (!IsSafeId(record.Id))
        {
            throw new ArgumentException("The dataset id is not valid.", nameof(record));
        }

        lock (_gate)
        {
            Directory.CreateDirectory(_folder);
            AtomicFile.WriteAllText(FileOf(record.Id), jsonl, new AtomicWrite(Flush: true, Retries: 2, Encoding: new UTF8Encoding(false)));
            ModelLabDatasetIndex index = ReadIndex();
            index.Datasets.Add(record);
            WriteIndex(index);
        }
    }

    /// <summary>Removes the dataset from the index, then deletes its file. Returns false when there was no such dataset.</summary>
    public bool Remove(string id)
    {
        if (!IsSafeId(id))
        {
            return false;
        }

        lock (_gate)
        {
            ModelLabDatasetIndex index = ReadIndex();
            if (index.Datasets.RemoveAll(dataset => string.Equals(dataset.Id, id, StringComparison.Ordinal)) == 0)
            {
                return false;
            }

            WriteIndex(index);
            string file = FileOf(id);
            if (File.Exists(file))
            {
                File.Delete(file);
            }

            return true;
        }
    }

    /// <summary>Whether an id has the shape the store generates: 32 lowercase hexadecimal characters.</summary>
    public static bool IsSafeId(string? id) => id is not null && SafeId.IsMatch(id);

    /// <summary>A new identifier for a dataset.</summary>
    public static string NewId() => Guid.NewGuid().ToString("N");

    private string FileOf(string id) => Path.Combine(_folder, id + ".jsonl");

    private ModelLabDatasetIndex ReadIndex()
    {
        if (!File.Exists(_indexPath))
        {
            return new ModelLabDatasetIndex();
        }

        ModelLabDatasetIndex? index = JsonSerializer.Deserialize<ModelLabDatasetIndex>(File.ReadAllText(_indexPath, Encoding.UTF8), Options);
        return index ?? new ModelLabDatasetIndex();
    }

    private void WriteIndex(ModelLabDatasetIndex index) =>
        AtomicFile.WriteAllText(_indexPath, JsonSerializer.Serialize(index, Options), new AtomicWrite(Flush: true, Retries: 2));
}
