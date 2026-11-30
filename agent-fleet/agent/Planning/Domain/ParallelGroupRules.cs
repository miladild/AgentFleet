namespace AgentFleet;

// The rules that decide whether steps may run side by side. Each reads the plan, the steps or the fleet settings and nothing else.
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

    // The machines of a tier that may take a step: a vision machine is never chosen for one.
    public static FleetNodeDefinition[] TierCandidates(FleetOptions fleet, string tier) =>
        fleet.Nodes.Where(node => !node.Vision && node.Tier == tier).ToArray();

    // The reason the steps cannot be checked for independence (the file they name, or the folder they name), or null when they do not overlap.
    public static string? FileOverlapReason(PlanRecord plan, IReadOnlyList<PlanStep> steps)
    {
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || !Directory.Exists(plan.WorkingDirectory))
        {
            return "the project folder is unavailable";
        }

        string root;
        try
        {
            root = Path.GetFullPath(plan.WorkingDirectory);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return "the project folder path is invalid";
        }

        string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var filesUsedByEarlierSteps = new HashSet<string>(comparer);

        foreach (PlanStep step in steps)
        {
            if (step.Files.Count == 0)
            {
                return $"step {step.Id} does not name files, so independence cannot be checked";
            }

            var stepFiles = new HashSet<string>(comparer);
            foreach (string requestedPath in step.Files)
            {
                string path;
                try
                {
                    if (string.IsNullOrWhiteSpace(requestedPath) || requestedPath.IndexOfAny(['\0', '\r', '\n']) >= 0)
                    {
                        return $"step {step.Id} has an invalid file path";
                    }

                    path = Path.GetFullPath(Path.IsPathFullyQualified(requestedPath)
                        ? requestedPath
                        : Path.Combine(root, requestedPath));
                }
                catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
                {
                    return $"step {step.Id} has an invalid file path";
                }

                // A whole folder could hold the other steps' files, so it cannot be shown to be separate from them.
                if (Directory.Exists(path) || Path.EndsInDirectorySeparator(requestedPath))
                {
                    return $"step {step.Id} names a whole folder";
                }

                if (!path.StartsWith(rootPrefix, comparison) || LinkedPaths.HasLinkedPathComponent(root, path))
                {
                    return $"step {step.Id} names a path outside the project or through a link";
                }

                stepFiles.Add(path);
            }

            if (stepFiles.Overlaps(filesUsedByEarlierSteps))
            {
                return "two steps name the same file";
            }

            filesUsedByEarlierSteps.UnionWith(stepFiles);
        }

        return null;
    }
}
