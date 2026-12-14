using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>The file the variant records are kept in: one JSON document with a list of variants.</summary>
internal sealed class ModelLabFile
{
    /// <summary>Every variant the lab has created and not yet deleted.</summary>
    public List<ModelLabVariant> Variants { get; set; } = [];
}

/// <summary>
/// The model lab's record of the variants it created. Each change reads the file, changes the list and writes the whole file
/// atomically, under one lock, so concurrent requests never lose each other's records. A file that cannot be read is an error,
/// not an empty list, so a later write never overwrites records it could not read.
/// </summary>
internal sealed class ModelLabStore
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    private readonly string _path;
    private readonly object _gate = new();

    /// <summary>Opens the store at a file path. The file and its folder are created on the first change.</summary>
    public ModelLabStore(string path)
    {
        _path = path;
    }

    /// <summary>Every variant, oldest first.</summary>
    public IReadOnlyList<ModelLabVariant> List()
    {
        lock (_gate)
        {
            return [.. Read().OrderBy(variant => variant.CreatedUtc)];
        }
    }

    /// <summary>The variant with the given id, or null.</summary>
    public ModelLabVariant? Find(string id)
    {
        lock (_gate)
        {
            return Read().FirstOrDefault(variant => string.Equals(variant.Id, id, StringComparison.Ordinal));
        }
    }

    /// <summary>Adds a variant and writes the file.</summary>
    public void Add(ModelLabVariant variant)
    {
        lock (_gate)
        {
            List<ModelLabVariant> all = Read();
            all.Add(variant);
            Write(all);
        }
    }

    /// <summary>Removes the variant with the given id. Returns false when there was none.</summary>
    public bool Remove(string id)
    {
        lock (_gate)
        {
            List<ModelLabVariant> all = Read();
            if (all.RemoveAll(variant => string.Equals(variant.Id, id, StringComparison.Ordinal)) == 0)
            {
                return false;
            }

            Write(all);
            return true;
        }
    }

    private List<ModelLabVariant> Read()
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        ModelLabFile? file = JsonSerializer.Deserialize<ModelLabFile>(File.ReadAllText(_path, Encoding.UTF8), Options);
        return file?.Variants ?? [];
    }

    private void Write(List<ModelLabVariant> variants) =>
        AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(new ModelLabFile { Variants = variants }, Options), new AtomicWrite(Flush: true, Retries: 2));
}
