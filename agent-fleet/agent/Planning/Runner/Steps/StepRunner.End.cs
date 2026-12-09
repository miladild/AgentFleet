namespace AgentFleet;

/// <summary>
/// The end of a step whose rounds are used up: its park, with the reason chosen by ExhaustedStepParking.
/// </summary>
internal sealed partial class StepRunner
{
    private sealed partial class StepRun
    {
        /// <summary>Parks a step whose rounds are used up, saying why: no test ran, no work done, the review or the check.</summary>
        private void ParkExhaustedStep() =>
            ExhaustedParking.Park(new StepEndState(_plan, _step, _lastUnverified, _lastReviewFailed, _lastCheckOutput, _best, _ladder.RoundsTotal));
    }
}
