using System.Text;
using System.Text.Json;

namespace AgentFleet;

internal sealed partial class FleetPlanStore
{
    internal void SaveWorkerBaseline(string planId, int stepId, int attempt, string machine, IReadOnlyDictionary<string, string> hashes)
    {
        string path = WorkerBaselinePath(planId, stepId, attempt);
        string temporary = path + ".tmp";
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(new WorkerWorkspaceBaseline(machine,
                new Dictionary<string, string>(hashes, StringComparer.OrdinalIgnoreCase)), SerializerOptions), new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
    }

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
            catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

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
