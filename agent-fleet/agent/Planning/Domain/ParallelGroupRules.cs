namespace AgentFleet;

// The rules that decide whether steps may run side by side. Each reads the plan or the steps and nothing else. The checks that
// read the project folder and the fleet settings are in ParallelGroupEnvironment (Planning/Runner/Parallel).
internal static class ParallelGroupRules
{
    // The group that starts at the step at start: the steps after it that share its parallel group, or only that step.
    public static int GroupEnd(IReadOnlyList<PlanStep> steps, int start)
    {
        string? group = steps[start].ParallelGroup;
        if (group is null)
        {
            return start + 1;
        }

        int end = start + 1;
        while (end < steps.Count && steps[end].ParallelGroup == group)
        {
            end++;
        }

        return end;
    }

    // The model tiers of the steps, each once, in step order.
    public static IEnumerable<string> DistinctTiers(IReadOnlyList<PlanStep> steps) =>
        steps.Select(step => step.Tier).Distinct(StringComparer.Ordinal);

    // Every step of the group has a tier of its own, so no two of them wait for the same machine.
    public static bool HasDistinctTiers(IReadOnlyList<PlanStep> steps) => DistinctTiers(steps).Count() == steps.Count;
}
