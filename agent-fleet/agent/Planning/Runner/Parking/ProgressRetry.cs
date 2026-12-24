namespace AgentFleet;

/// <summary>
/// Whether a step whose repair ladder just ended is getting better: the failing-check count of its best round, compared pass by
/// pass. Read from the run log, so it needs nothing the runner does not already write.
/// </summary>
internal static class ProgressRetry
{
    /// <summary>
    /// The counts to say when the pass that just ended earns an extra retry: the previous pass's best count and this one's, when
    /// this one is strictly lower and no check hung or was killed. Null when the step is not converging.
    /// </summary>
    /// <param name="passes">The step's passes, oldest first.</param>
    internal static (int From, int To)? Converging(IReadOnlyList<StepPass> passes)
    {
        if (passes.Count < 2 || Hung(passes[^1]))
        {
            return null;
        }

        return BestCount(passes[^2]) is { } from && BestCount(passes[^1]) is { } to && to < from ? (from, to) : null;
    }

    // A check killed at its time limit, an attempt that ran out of time, or the stuck guard stepping in.
    private static bool Hung(StepPass pass) =>
        pass.StepEvents.Any(runEvent => runEvent.Kind is RunEventKind.CheckBounded or RunEventKind.TimedOut or RunEventKind.StuckGuard);

    // The lowest failing-check count of the pass; null when no round had one.
    private static int? BestCount(StepPass pass) =>
        pass.StepEvents.Where(runEvent => IsCountedRound(runEvent) && runEvent.FailureSignatureSize > 0).Min(runEvent => runEvent.FailureSignatureSize);

    // A round that failed, or one that was undone because it left the step worse (that event carries the best round's count).
    // A round that broke tests that passed before does not count: its lower number is no progress.
    private static bool IsCountedRound(PlanRunEvent runEvent) =>
        (runEvent.Kind == RunEventKind.RoundClassified && runEvent.BrokenTests is not > 0 && !string.Equals(runEvent.FailureClass, "Passed", StringComparison.Ordinal)) ||
        (runEvent.Kind == RunEventKind.RoundRolledBack && string.Equals(runEvent.FailureClass, "RolledBack", StringComparison.Ordinal));
}
