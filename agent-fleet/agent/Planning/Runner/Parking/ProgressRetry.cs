namespace AgentFleet;

/// <summary>
/// Whether a step whose repair ladder just ended is getting better: the failing-check count of its best round, compared pass by
/// pass. Read from the run log, so it needs nothing the runner does not already write.
/// </summary>
internal static class ProgressRetry
{
    /// <summary>The best (lowest) failing-check counts of a step's passes since it was last given a fresh start, oldest first.</summary>
    /// <param name="plan">The plan whose run log is read.</param>
    /// <param name="stepId">The step.</param>
    /// <param name="hung">True when a pass of this chain had a check killed at its time limit, an attempt that ran out of time or the stuck guard step in.</param>
    internal static IReadOnlyList<int> BestPerPass(PlanRecord plan, int stepId, out bool hung)
    {
        var passes = new List<int> { 0 };
        hung = false;
        foreach (PlanRunEvent runEvent in plan.Events ?? [])
        {
            bool restart = runEvent.Kind == RunEventKind.RetryApproved && (runEvent.StepId is null || runEvent.StepId == stepId);
            if (restart)
            {
                passes = [0];
                hung = false;
                continue;
            }

            if (runEvent.StepId != stepId)
            {
                continue;
            }

            if (runEvent.Kind == RunEventKind.StepRetried)
            {
                if (string.Equals(runEvent.FailureClass, FleetPlanStore.AutoRetryClass, StringComparison.Ordinal))
                {
                    passes.Add(0);
                }
                else
                {
                    passes = [0];
                }

                hung = false;
                continue;
            }

            if (runEvent.Kind is RunEventKind.CheckBounded or RunEventKind.TimedOut or RunEventKind.StuckGuard)
            {
                hung = true;
            }
            else if (IsCountedRound(runEvent) && runEvent.FailureSignatureSize is > 0 and var size)
            {
                int best = passes[^1];
                passes[^1] = best == 0 ? size : Math.Min(best, size);
            }
        }

        return passes;
    }

    /// <summary>
    /// The counts to say when the pass that just ended earns an extra retry: the previous pass's best count and this one's, when
    /// this one is strictly lower and no check hung or was killed. Null when the step is not converging.
    /// </summary>
    /// <param name="plan">The plan whose run log is read.</param>
    /// <param name="stepId">The step.</param>
    internal static (int From, int To)? Converging(PlanRecord plan, int stepId)
    {
        IReadOnlyList<int> passes = BestPerPass(plan, stepId, out bool hung);
        if (hung || passes.Count < 2 || passes[^1] == 0 || passes[^2] == 0 || passes[^1] >= passes[^2])
        {
            return null;
        }

        return (passes[^2], passes[^1]);
    }

    // A round that failed, or one that was undone because it left the step worse (that event carries the best round's count).
    private static bool IsCountedRound(PlanRunEvent runEvent) =>
        (runEvent.Kind == RunEventKind.RoundClassified && !string.Equals(runEvent.FailureClass, "Passed", StringComparison.Ordinal)) ||
        (runEvent.Kind == RunEventKind.RoundRolledBack && string.Equals(runEvent.FailureClass, "RolledBack", StringComparison.Ordinal));
}
