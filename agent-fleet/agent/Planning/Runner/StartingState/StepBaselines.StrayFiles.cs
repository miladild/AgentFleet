namespace AgentFleet;

/// <summary>
/// Reports the files a step created that no step of the plan names.
/// </summary>
internal sealed partial class StepBaselines
{
    /// <summary>
    /// Lists the files a step created that no step of the plan names, relative to the project folder, up to the limit. Small models leave
    /// scratch files behind ("test-slug.js" next to the real test) and a check such as `node --test` then picks them up. This only reports
    /// them; the runner removes the files a test run itself created (see TestRunLeftovers) and the scratch files of a passed step
    /// (see TestRunLeftovers.ScratchFiles) elsewhere, and a stray file that is neither is left in place. The notes name the first ten; the extra round for unnamed files asks for
    /// all of them, so it can say how many more there are. A file that a fixed test loads is not one of them: the step has to create it.
    /// </summary>
    internal string[] StrayFiles(PlanRecord plan, PlanStep step, int limit = 10)
    {
        if (FilesAtStart(plan, step) is not { } before || before.Count == 0 && !Directory.Exists(plan.WorkingDirectory ?? string.Empty))
        {
            return [];
        }

        // A step that names a folder ("test/") or a pattern ("test/*.test.ts") names what it puts there.
        string[] named = [.. plan.Steps.SelectMany(other => FleetPlanContext.DeclaredPaths(plan, other))];
        string root = plan.WorkingDirectory ?? string.Empty;
        HashSet<string> loadedByTests = FilesTestsLoad.Of(root, plan.FrozenFilesOf().Select(test => test.Path));
        return [.. FleetPlanContext.SnapshotFiles(plan.WorkingDirectory)
            .Where(file => !before.Contains(file) && !named.Any(declared => FleetPlanContext.Names(declared, file)) && !loadedByTests.Loads(file))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(file => Path.GetRelativePath(root, file))];
    }
}
