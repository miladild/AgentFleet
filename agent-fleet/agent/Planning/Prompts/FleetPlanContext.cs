namespace AgentFleet;

/// <summary>Helpers that describe a plan's files and task ids for the prompts the fleet sends to a model.</summary>
internal static partial class FleetPlanContext
{
    /// <summary>The task id the fleet records for a whole plan.</summary>
    public static string PlanTaskId(string planId) => $"plan-{planId}";

    /// <summary>The task id the fleet records for one step of a plan.</summary>
    public static string StepTaskId(string planId, int stepId) => $"plan-{planId}-step-{stepId}";

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", "bin", "obj", ".next", "dist", "build", "target", "__pycache__", ".venv", "venv", ".idea", ".vs", ".vscode", "coverage"
    };

    /// <summary>
    /// Every file in the project folder (bounded, skipping build output and dependency folders), so what a step
    /// created can be told apart from what was already there.
    /// </summary>
    public static HashSet<string> SnapshotFiles(string? workingDirectory, int limit = 5000)
    {
        var files = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
        {
            return files;
        }

        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(workingDirectory));
        while (pending.Count > 0 && files.Count < limit)
        {
            string directory = pending.Pop();
            try
            {
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    if (files.Count < limit)
                    {
                        files.Add(file);
                    }
                }

                foreach (string child in Directory.EnumerateDirectories(directory))
                {
                    if (!SkippedFolders.Contains(Path.GetFileName(child)) &&
                        (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                    {
                        pending.Push(child);
                    }
                }
            }
            catch (Exception exception) when (FileErrors.IsExpected(exception))
            {
                // A folder that cannot be read simply is not part of the snapshot.
            }
        }

        return files;
    }
}
