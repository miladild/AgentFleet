namespace AgentFleet;

// Where a step stands on the repair ladder while its loop runs: the rung, the rounds spent on it and the rounds spent in all.
internal sealed partial class PlanRunner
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
}
