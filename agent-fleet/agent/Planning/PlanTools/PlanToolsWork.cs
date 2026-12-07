namespace AgentFleet;

/// <summary>The snapshot and restore result types that PlanTools hands out.</summary>
internal sealed partial class PlanTools
{
    /// <summary>
    /// What the plan had changed or created in a git project at one moment: the files git sees as changed or new (not
    /// ignored) with their contents, and what else it takes to put the project back exactly so: which of them git did not
    /// track, which tracked files were deleted, and which changed files were too big to keep (those cannot be put back).
    /// Taken before an attempt, so the attempt cannot throw earlier work away, and after a round, as a checkpoint.
    /// </summary>
    internal sealed record WorkSnapshot(
        string Head,
        IReadOnlyDictionary<string, byte[]> Files,
        IReadOnlySet<string> Untracked,
        IReadOnlySet<string> Deleted,
        IReadOnlySet<string> Uncaptured);

    /// <summary>What putting the project back to a snapshot did.</summary>
    /// <param name="Restored">The files written back, removed or checked out again, as paths inside the project.</param>
    /// <param name="Left">Changed files it could not put back (too big to keep, or behind a link).</param>
    /// <param name="Refusal">Why nothing was done, when the project is not in a state it can reason about.</param>
    internal sealed record WorkRestore(IReadOnlyList<string> Restored, IReadOnlyList<string> Left, string? Refusal = null);
}
