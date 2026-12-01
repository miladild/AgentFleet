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

        string? root = FullPathOrNull(plan.WorkingDirectory);
        if (root is null)
        {
            return "the project folder path is invalid";
        }

        var filesUsedByEarlierSteps = new HashSet<string>(PathComparer);
        foreach (PlanStep step in steps)
        {
            if (step.Files.Count == 0)
            {
                return $"step {step.Id} does not name files, so independence cannot be checked";
            }

            (HashSet<string> stepFiles, string? problem) = ResolveStepFiles(step, root);
            if (problem is not null)
            {
                return problem;
            }

            if (stepFiles.Overlaps(filesUsedByEarlierSteps))
            {
                return "two steps name the same file";
            }

            filesUsedByEarlierSteps.UnionWith(stepFiles);
        }

        return null;
    }

    // The full paths of the files a step names, or the reason one of them cannot be checked for independence.
    private static (HashSet<string> Paths, string? Problem) ResolveStepFiles(PlanStep step, string root)
    {
        var paths = new HashSet<string>(PathComparer);
        foreach (string requested in step.Files)
        {
            string? path = DeclaredFullPath(requested, root);
            if (path is null)
            {
                return (paths, $"step {step.Id} has an invalid file path");
            }

            // A whole folder could hold the other steps' files, so it cannot be shown to be separate from them.
            if (Directory.Exists(path) || Path.EndsInDirectorySeparator(requested))
            {
                return (paths, $"step {step.Id} names a whole folder");
            }

            if (!IsInsideProject(root, path))
            {
                return (paths, $"step {step.Id} names a path outside the project or through a link");
            }

            paths.Add(path);
        }

        return (paths, null);
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static string? FullPathOrNull(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    // The full path of a file a step names, relative to the project folder, or null when the name cannot be a path.
    private static string? DeclaredFullPath(string requested, string root)
    {
        if (string.IsNullOrWhiteSpace(requested) || requested.IndexOfAny(['\0', '\r', '\n']) >= 0)
        {
            return null;
        }

        return FullPathOrNull(Path.IsPathFullyQualified(requested) ? requested : Path.Combine(root, requested));
    }

    private static bool IsInsideProject(string root, string path)
    {
        string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return path.StartsWith(rootPrefix, PathComparison) && !LinkedPaths.HasLinkedPathComponent(root, path);
    }
}
