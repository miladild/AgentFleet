namespace AgentFleet;

/// <summary>
/// Decides which of a round's changed files count as progress on a step, and whether a file is one the step names.
/// </summary>
internal static class StepFileRules
{
    /// <summary>
    /// Returns the changed files that count as progress. A package manager's lock file or a build cache rewritten as a
    /// side effect is not progress on the step, unless the step names it.
    /// </summary>
    internal static IReadOnlyList<string> MeaningfulFiles(PlanRecord plan, PlanStep step, IEnumerable<string> changedFiles) =>
        changedFiles.Where(file => !RepairLadder.IsNotProgress(file) || StepNames(plan, step, file)).ToArray();

    /// <summary>
    /// Whether a changed file is one the step names: exactly, or under a pattern or a folder the step lists.
    /// </summary>
    internal static bool StepNames(PlanRecord plan, PlanStep step, string relative)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory))
        {
            return false;
        }

        string full = Path.GetFullPath(Path.Combine(plan.WorkingDirectory, relative.Replace('/', Path.DirectorySeparatorChar)));
        return FleetPlanContext.DeclaredPaths(plan, step).Any(declared => FleetPlanContext.Names(declared, full));
    }
}
