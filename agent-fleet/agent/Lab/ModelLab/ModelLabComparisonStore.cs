using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>The file the comparisons are kept in: one JSON document with the newest comparisons.</summary>
internal sealed class ModelLabComparisonFile
{
    /// <summary>The kept comparisons, in any order.</summary>
    public List<ModelLabComparison> Comparisons { get; set; } = [];
}

/// <summary>
/// The lab's record of comparisons, one atomic JSON file. A file that cannot be read is an error, not an empty list, so a
/// later write never overwrites records it could not read. The oldest finished comparisons are dropped past the limit.
/// </summary>
internal sealed class ModelLabComparisonStore
{
    /// <summary>How many comparisons the file keeps.</summary>
    public const int Keep = 200;

    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly string _path;
    private readonly object _gate = new();

    /// <summary>Opens the store at a file path. The file and its folder are created on the first save.</summary>
    public ModelLabComparisonStore(string path)
    {
        _path = path;
    }

    /// <summary>Every kept comparison, newest first.</summary>
    public IReadOnlyList<ModelLabComparison> List()
    {
        lock (_gate)
        {
            return [.. Read().OrderByDescending(comparison => comparison.StartedUtc)];
        }
    }

    /// <summary>The comparison with the given id, or null.</summary>
    public ModelLabComparison? Find(string id)
    {
        lock (_gate)
        {
            return Read().FirstOrDefault(comparison => string.Equals(comparison.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>Adds a comparison or replaces the one with its id, then writes the file.</summary>
    public void Save(ModelLabComparison comparison)
    {
        lock (_gate)
        {
            List<ModelLabComparison> all = Read();
            all.RemoveAll(existing => string.Equals(existing.Id, comparison.Id, StringComparison.Ordinal));
            all.Add(comparison);
            if (all.Count > Keep)
            {
                all = [.. all.OrderByDescending(existing => existing.StartedUtc).Take(Keep)];
            }

            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(new ModelLabComparisonFile { Comparisons = all }, Options), new AtomicWrite(Flush: true, Retries: 2));
        }
    }

    private List<ModelLabComparison> Read()
    {
        if (!File.Exists(_path)) return [];
        ModelLabComparisonFile? file = JsonSerializer.Deserialize<ModelLabComparisonFile>(File.ReadAllText(_path, Encoding.UTF8), Options);
        return file?.Comparisons ?? [];
    }
}
