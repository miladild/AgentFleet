namespace AgentFleet;

internal sealed partial class WorkerWorkspaceSession
{
    internal static WorkerWorkspaceRecoveryAnalysis AnalyzeInterruptedFiles(
        PlanRecord plan,
        PlanStep step,
        IReadOnlyDictionary<string, string> baseline,
        IReadOnlyDictionary<string, string> remote,
        IReadOnlyDictionary<string, string> hub)
    {
        var changed = new List<string>();
        var apply = new List<string>();
        var conflicts = new List<string>();
        string root = Path.GetFullPath(plan.WorkingDirectory ?? string.Empty);
        string[] paths = baseline.Keys.Concat(remote.Keys).Concat(hub.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string relative in paths)
        {
            if (!IsSafeRelative(relative))
            {
                conflicts.Add(relative);
                continue;
            }

            if (SameFile(remote, baseline, relative)) continue;

            changed.Add(relative);
            string fullPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            bool named = FleetPlanContext.DeclaredPaths(plan, step).Any(declared => FleetPlanContext.Names(declared, fullPath));
            if (!named)
            {
                conflicts.Add(relative);
                continue;
            }

            if (SameFile(hub, remote, relative)) continue;
            if (SameFile(hub, baseline, relative))
            {
                apply.Add(relative);
                continue;
            }

            conflicts.Add(relative);
        }

        return new WorkerWorkspaceRecoveryAnalysis(changed, apply, conflicts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    // Two copies agree when both lack the file, or both hold it with the same hash.
    private static bool SameFile(IReadOnlyDictionary<string, string> left, IReadOnlyDictionary<string, string> right, string relative)
    {
        bool leftExists = left.TryGetValue(relative, out string? leftHash);
        bool rightExists = right.TryGetValue(relative, out string? rightHash);
        return leftExists == rightExists && (!leftExists || string.Equals(leftHash, rightHash, StringComparison.Ordinal));
    }
}
