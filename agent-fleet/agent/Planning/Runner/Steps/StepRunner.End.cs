namespace AgentFleet;

// How a step that did not get done is parked.
internal sealed partial class StepRunner
{
    private sealed partial class StepRun
    {
        /// <summary>Parks a step whose rounds are used up, saying why: no test ran, no work done, the review or the check.</summary>
        private void ParkExhaustedStep()
        {
            int roundsTotal = _ladder.RoundsTotal;
            int attemptsUsed = Store.Get(_plan.Id)?.Steps.FirstOrDefault(candidate => candidate.Id == _step.Id)?.Attempts ?? 0;
            string rounds = $"{roundsTotal} round{(roundsTotal == 1 ? string.Empty : "s")} over {attemptsUsed} attempt{(attemptsUsed == 1 ? string.Empty : "s")}";
            string kept = _best is null
                ? string.Empty
                : $" The project is left as it was after its best round (round {_best.Round}, {_best.Score.Describe()}).";
            if (_lastUnverified == UnverifiedPass.NoTestsRan)
            {
                Parking.ParkStep(_plan, _step, $"Its check ran no test after {rounds}.", ParkCause.NoTestsRan,
                    reason: $"Step {_step.Id} ({_step.Title}) was not done: after {rounds} its check still passed without running a single test (the test runner counted only a file, " +
                            "which happens when the test file registers no test), so the check cannot show that the work is done. Retry it, or skip it if the work is already in place.");
                return;
            }

            if (_lastUnverified is not null)
            {
                bool testsOnly = _lastUnverified == UnverifiedPass.NoTest;
                Parking.ParkStep(_plan, _step, $"Did not do its work after {rounds}: {(testsOnly ? "no test file it names changed" : "nothing it names changed")}.", ParkCause.NoChange,
                    reason: $"Step {_step.Id} ({_step.Title}) was not done: after {rounds} it still changed {(testsOnly ? "none of the test files it names" : "none of the files it names")}, " +
                            "and its check passes without that, so the check cannot show that the work is done. Retry it, or skip it if the work is already in place.");
                return;
            }

            if (_lastReviewFailed)
            {
                Parking.ParkStep(_plan, _step, $"Its reviewer was not satisfied after {rounds}.{kept}", ParkCause.Review,
                    reason: $"Step {_step.Id} ({_step.Title}) passed its check but a reviewer that did not write the code still found its requirements unmet after {rounds}: " +
                            $"every rung of the repair ladder had its rounds.{kept} The reviewer's findings are in the run log. Retry it, or skip it if the reviewer is wrong.");
                return;
            }

            if (TestRulings.SuspectTestNames(_plan, _step, _lastCheckOutput) is { } suspects)
            {
                string note = $"The model says the fixed test {suspects} is wrong, and the fixed tests still fail: look at the test.";
                Parking.ParkStep(_plan, _step, note, ParkCause.TestSuspect,
                    reason: $"Step {_step.Id} ({_step.Title}) did not pass its check after {rounds}. {note}{kept}");
                return;
            }

            Parking.ParkStep(_plan, _step, $"Did not pass its check after {rounds}.{kept}", ParkCause.CheckKeptFailing,
                reason: $"Step {_step.Id} ({_step.Title}) did not pass its check after {rounds}: every rung of the repair ladder had its rounds.{kept}");
        }
    }
}
