namespace AgentFleet;

/// <summary>
/// Which machine and workspace a step's next call goes to, and the failures that steer that choice. A round that a failing
/// machine gave no verdict is handled in StepRunner.StepRun.NoVerdict.cs.
/// </summary>
internal sealed partial class StepRunner
{
    /// <summary>Where the next call and the next workspace of a step go, and what failed lately.</summary>
    private sealed class StepRouting(string? modelOverride, string? workspaceOverride, int waits)
    {
        public string? ModelOverride { get; set; } = modelOverride;

        public string? WorkspaceOverride { get; set; } = workspaceOverride;

        public int Waits { get; set; } = waits;

        // Since when no worker of the step's tier has been ready; null once a worker was chosen.
        public DateTimeOffset? NoWorkerSince { get; set; }

        // Machines that failed since the step last waited or got an answer. A failed call may move to another machine at
        // once, but never to one that failed a moment ago: with the worker and the hub both down that would bounce between
        // them as fast as the refusals come back, instead of waiting.
        public HashSet<string> FailedModels { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> FailedWorkspaces { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
