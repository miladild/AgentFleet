namespace AgentFleet;

/// <summary>Records the files a plan step declares as artifacts, and maps each file to a media type for the context store.</summary>
internal sealed partial class PlanContextRecorder
{
    /// <summary>Records the step's declared files as artifacts of the step's task, in the order they are declared.</summary>
    private IReadOnlyList<FleetArtifact> RecordStepFiles(string contextId, PlanRecord plan, PlanStep step, string stepTask) =>
        ProjectFiles(plan, step).Select(path => _store.RecordArtifact(contextId, stepTask, path, MediaTypeFor(path))).ToList();

    // The step's declared files that exist inside the project folder, not through a link; a pattern stands for the files it matches.
    private static IEnumerable<string> ProjectFiles(PlanRecord plan, PlanStep step) =>
        FleetPlanContext.DeclaredPaths(plan, step)
            .SelectMany(path => FleetPlanContext.IsPattern(path) ? FleetPlanContext.PatternFiles(path).Take(20) : File.Exists(path) ? [path] : [])
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private static string MediaTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".json" => "application/json",
        ".md" => "text/markdown",
        ".html" or ".htm" => "text/html",
        ".js" or ".mjs" or ".cjs" => "text/javascript",
        ".ts" or ".tsx" => "text/typescript",
        ".cs" => "text/x-csharp",
        _ => "text/plain"
    };
}
