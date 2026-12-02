namespace AgentFleet;

/// <summary>
/// The rules that decide whether steps may run side by side. Each reads the plan or the steps and nothing else. The checks that
/// read the project folder and the fleet settings are in ParallelGroupEnvironment (Planning/Runner/Parallel).
/// </summary>
internal static class ParallelGroupRules
{
    /// <summary>
    /// The index just past the group that starts at the step at start: the steps after it that share its parallel group, or
    /// only that step when it has none.
    /// </summary>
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

    /// <summary>The model tiers the steps use, each once, in step order.</summary>
    public static IEnumerable<string> DistinctTiers(IReadOnlyList<PlanStep> steps) =>
        steps.Select(step => step.Tier).Distinct(StringComparer.Ordinal);

    /// <summary>True when every step of the group has a tier of its own, so no two of them wait for the same machine.</summary>
    public static bool HasDistinctTiers(IReadOnlyList<PlanStep> steps) => DistinctTiers(steps).Count() == steps.Count;
}
