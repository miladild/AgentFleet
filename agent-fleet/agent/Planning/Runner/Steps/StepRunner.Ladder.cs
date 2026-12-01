namespace AgentFleet;

// Where a step stands on the repair ladder while its loop runs: the rung, the rounds spent on it and the rounds spent in all.
internal sealed partial class StepRunner
{
    /// <summary>The rung and round counters of one step, moved as the step climbs the ladder and as rounds are charged to it.</summary>
    private sealed class StepLadder(RepairPosition position)
    {
        public int Rung { get; set; } = position.Rung;

        public int RoundsInRung { get; set; } = position.RoundsInRung;

        public int RoundsTotal { get; set; } = position.RoundsTotal;

        /// <summary>The number of the round that runs next on the current rung.</summary>
        public int Round => RoundsInRung + 1;
    }

    /// <summary>
    /// A restart that landed after the last round of a rung and before the climb was written down: the climb is made now.
    /// Returns true when the ladder gives up on the step.
    /// </summary>
    private async Task<bool> ClimbSpentRungOnRestartAsync(PlanRecord plan, PlanStep step, int firstAttempt, StepLadder ladder,
        StepRouting routing, string? hub, bool hubAllowed, CancellationToken cancellationToken)
    {
        int restartRounds = RoundsAllowed(Rewrites(plan, step, ladder.Rung, routing.ModelOverride ?? routing.WorkspaceOverride ?? step.Machine));
        if (ladder.RoundsInRung < restartRounds) return false;

        RepairDecision spent = RepairLadder.Decide(ladder.Rung, ladder.RoundsInRung, restartRounds, noChange: false, string.Empty, hubRungAvailable: false);
        if (spent.Move == RepairMove.GiveUp) return true;

        routing.ModelOverride = await ClimbAsync(plan, step, spent, ladder.Rung, firstAttempt, step.Tier, routing.ModelOverride, routing.WorkspaceOverride, null, hub, hubAllowed, cancellationToken);
        ladder.Rung = spent.ToRung;
        ladder.RoundsInRung = 0;
        return false;
    }
}
