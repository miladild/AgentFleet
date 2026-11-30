namespace AgentFleet;

// Which of the files a round changed count for its step.
internal static class StepFileRules
{
    // A package manager's lock file or a build cache rewritten as a side effect is not progress on the step.
    internal static IReadOnlyList<string> MeaningfulFiles(PlanRecord plan, PlanStep step, IEnumerable<string> changedFiles) =>
        changedFiles.Where(file => !RepairLadder.IsNotProgress(file) || StepNames(plan, step, file)).ToArray();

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
