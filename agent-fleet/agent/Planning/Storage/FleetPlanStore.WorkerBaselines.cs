using System.Text;
using System.Text.Json;

namespace AgentFleet;

/// <summary>
/// Saves, reads and deletes the worker baseline of a step attempt: the file hashes the worker started the attempt
/// from.
/// </summary>
internal sealed partial class FleetPlanStore
{
    /// <summary>Saves the file hashes a worker started a step attempt from, with the machine it ran on.</summary>
    internal void SaveWorkerBaseline(string planId, int stepId, int attempt, string machine, IReadOnlyDictionary<string, string> hashes)
    {
        string path = WorkerBaselinePath(planId, stepId, attempt);
        lock (_lock)
        {
            JsonFile.Write(path, new WorkerWorkspaceBaseline(machine,
                new Dictionary<string, string>(hashes, StringComparer.OrdinalIgnoreCase)), SerializerOptions);
        }
    }

    /// <summary>Reads a step attempt's worker baseline, or null when none is stored or the file cannot be read.</summary>
    internal WorkerWorkspaceBaseline? GetWorkerBaseline(string planId, int stepId, int attempt)
    {
        string path = WorkerBaselinePath(planId, stepId, attempt);
        lock (_lock)
        {
            if (!File.Exists(path)) return null;
            try
            {
                return JsonSerializer.Deserialize<WorkerWorkspaceBaseline>(File.ReadAllText(path), SerializerOptions);
            }
            catch (Exception exception) when (FileErrors.IsExpectedOrJson(exception))
            {
                return null;
            }
        }
    }

    /// <summary>Deletes a step attempt's worker baseline and any leftover temporary copy of it.</summary>
    internal void DeleteWorkerBaseline(string planId, int stepId, int attempt)
    {
        string path = WorkerBaselinePath(planId, stepId, attempt);
        lock (_lock)
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".tmp")) File.Delete(path + ".tmp");
        }
    }

    private string WorkerBaselinePath(string planId, int stepId, int attempt)
    {
        if (!PlanId.IsValid(planId) || stepId < 1 || attempt < 1) throw new ArgumentException("Invalid worker baseline identity.");
        return Path.Combine(WorkerBaselinesDirectory, planId, $"{stepId}-{attempt}.baseline");
    }
}
