using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Bench result store, the storage side: reads, appends and deletes the rows in the JSON lines file.
/// </summary>
internal sealed partial class BenchResultStore
{
    /// <summary>Removes every run of one import. Returns how many were removed, or null when no run has that import id.</summary>
    public int? Delete(string importId)
    {
        lock (_gate)
        {
            if (!File.Exists(_path)) return null;
            List<string> kept = [];
            int removed = 0;
            foreach (string line in File.ReadAllLines(_path))
            {
                // A line that cannot be read is kept as it is, so a rewrite never drops data it does not understand.
                if (string.Equals(TryReadRow(line)?.ImportId, importId, StringComparison.Ordinal)) removed++;
                else kept.Add(line);
            }

            if (removed == 0) return null;
            AtomicFile.WriteAllText(_path, string.Concat(kept.Select(line => line + Environment.NewLine)), new AtomicWrite(Encoding: Utf8));
            return removed;
        }
    }

    private List<BenchResultRow> ReadRows()
    {
        if (!File.Exists(_path)) return [];
        return File.ReadLines(_path).Select(TryReadRow).OfType<BenchResultRow>().ToList();
    }

    private static BenchResultRow? TryReadRow(string line)
    {
        try
        {
            BenchResultRow? row = JsonSerializer.Deserialize<BenchResultRow>(line, JsonOptions);
            if (row is null || string.IsNullOrEmpty(row.ImportId) || string.IsNullOrEmpty(row.PlanId) ||
                string.IsNullOrEmpty(row.Task) || string.IsNullOrEmpty(row.Status) || row.ImportedAtUtc == default)
            {
                return null;
            }

            return row with
            {
                Model = row.Model ?? NotRecorded,
                Nodes = row.Nodes ?? [],
                ParkCauses = row.ParkCauses ?? string.Empty,
                FalseAccept = row.Status == Done && !row.HiddenPass,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private void Append(IReadOnlyList<BenchResultRow> rows)
    {
        string text = string.Concat(rows.Select(row => JsonSerializer.Serialize(row, JsonOptions) + "\n"));
        if (EndsWithoutLineBreak()) text = "\n" + text;
        File.AppendAllText(_path, text, Utf8);
    }

    // After an interrupted write the last line may lack its line break; a new line must not be glued onto it.
    private bool EndsWithoutLineBreak()
    {
        if (!File.Exists(_path)) return false;
        using FileStream stream = File.OpenRead(_path);
        if (stream.Length == 0) return false;
        stream.Seek(-1, SeekOrigin.End);
        return stream.ReadByte() != '\n';
    }
}
