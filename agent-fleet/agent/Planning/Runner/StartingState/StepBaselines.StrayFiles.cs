namespace AgentFleet;

/// <summary>
/// Reports the files a step created that no step of the plan names.
/// </summary>
internal sealed partial class StepBaselines
{
    /// <summary>
    /// Lists the files a step created that no step of the plan names, relative to the project folder, up to the limit. Small models leave
    /// scratch files behind ("test-slug.js" next to the real test) and a check such as `node --test` then picks them up. Reported, never
    /// deleted: the fleet does not remove files it did not write. The notes name the first ten; the extra round for unnamed files asks for
    /// all of them, so it can say how many more there are.
    /// </summary>
    internal string[] StrayFiles(PlanRecord plan, PlanStep step, int limit = 10)
    {
        if (FilesAtStart(plan, step) is not { } before || before.Count == 0 && !Directory.Exists(plan.WorkingDirectory ?? string.Empty))
        {
            return [];
        }

        // A step that names a folder ("test/") or a pattern ("test/*.test.ts") names what it puts there.
        string[] named = plan.Steps.SelectMany(other => FleetPlanContext.DeclaredPaths(plan, other)).ToArray();
        string root = plan.WorkingDirectory ?? string.Empty;
        return FleetPlanContext.SnapshotFiles(plan.WorkingDirectory)
            .Where(file => !before.Contains(file) && !named.Any(declared => FleetPlanContext.Names(declared, file)))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(file => Path.GetRelativePath(root, file))
            .ToArray();
    }
}
