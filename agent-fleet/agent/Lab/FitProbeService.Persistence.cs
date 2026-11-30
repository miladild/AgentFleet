using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace AgentFleet;

// Reading and writing the probe history file and the job markers on disk.
internal sealed partial class FitProbeService
{
    private void AppendHistory(FitProbeHistoryEntry entry)
    {
        try
        {
            string line = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
            lock (_historyGate) File.AppendAllText(_historyPath, line);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Could not save a fit measurement for {Node}.", entry.Node);
        }
    }

    private void WriteJobMarker(Job job)
    {
        string path = MarkerPath(job.Id);
        File.WriteAllText(path, JsonSerializer.Serialize(new PersistedJob(
            job.Id, job.Node, job.Model, job.Root.AbsoluteUri, job.Address, job.Force, job.StartedAtUtc), JsonOptions));
    }

    private void LoadInterruptedJobs()
    {
        foreach (string path in Directory.EnumerateFiles(_labDirectory, "fit-active-*.json"))
        {
            try
            {
                PersistedJob? persisted = JsonSerializer.Deserialize<PersistedJob>(File.ReadAllText(path), JsonOptions);
                if (persisted is null || !Uri.TryCreate(persisted.Root, UriKind.Absolute, out Uri? root)) continue;
                Job recovered = new(persisted.Id, persisted.Node, persisted.Model, root, persisted.Address, persisted.Force,
                    Thresholds(), persisted.StartedAtUtc);
                foreach (FitProbeHistoryEntry entry in ReadHistory().Where(entry => entry.JobId == persisted.Id).OrderBy(entry => entry.Context))
                    recovered.AddResult(ToResult(entry));
                recovered.Finish("incomplete", "The service restarted while this measurement was running.");
                _jobs[persisted.Id] = recovered;
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                _logger.LogWarning(exception, "Could not recover an interrupted fit measurement.");
            }
        }
    }

    private void DeleteJobMarker(string id)
    {
        try
        {
            string path = MarkerPath(id);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "Could not clear a fit measurement marker.");
        }
    }

    private string MarkerPath(string id) => Path.Combine(_labDirectory, $"fit-active-{id}.json");

    private FitProbeHistoryEntry[] ReadHistory()
    {
        lock (_historyGate)
        {
            if (!File.Exists(_historyPath)) return [];
            try
            {
                return File.ReadLines(_historyPath)
                    .Where(line => !string.IsNullOrWhiteSpace(line))
                    .Select(TryReadHistoryLine)
                    .OfType<FitProbeHistoryEntry>()
                    .ToArray();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(exception, "Could not read fit measurement history.");
                return [];
            }
        }
    }

    private static FitProbeHistoryEntry? TryReadHistoryLine(string line)
    {
        try { return JsonSerializer.Deserialize<FitProbeHistoryEntry>(line, JsonOptions); }
        catch (JsonException) { return null; }
    }

    /// <summary>Every recorded measurement of one machine and model, from every run, in the order they were written.</summary>
    internal FitProbeHistoryEntry[] HistoryFor(string node, string model) => ReadHistory()
        .Where(entry => string.Equals(entry.Node, node, StringComparison.Ordinal) && string.Equals(entry.Model, model, StringComparison.Ordinal))
        .ToArray();
}
