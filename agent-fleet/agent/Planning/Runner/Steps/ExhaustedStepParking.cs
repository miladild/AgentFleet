namespace AgentFleet;

/// <summary>
/// What a step that ran out of rounds left behind, for its park: the last reason a passing check could not show the work done,
/// whether the last review failed, the last check's output, the best round and how many rounds the step had.
/// </summary>
internal sealed record StepEndState(PlanRecord Plan, PlanStep Step, string? LastUnverified, bool LastReviewFailed, string? LastCheckOutput,
    StepCheckpoint? Best, int RoundsTotal);

/// <summary>
/// How a step that did not get done is parked: the reason is recorded on the park so that whoever reads the plan can see why
/// the step stopped.
/// </summary>
internal sealed class ExhaustedStepParking(StepParking parking, FrozenTestKeeper frozenTests, IStepRoundRunStore store)
{
    /// <summary>Parks a step whose rounds are used up, saying why: no test ran, no work done, the review or the check.</summary>
    public void Park(StepEndState end)
    {
        string rounds = DescribeRoundsUsed(end);
        if (end.LastUnverified == UnverifiedPass.NoTestsRan)
        {
            ParkNoTestsRan(end, rounds);
            return;
        }

        if (end.LastUnverified is not null)
        {
            ParkNoChange(end, rounds, testsOnly: end.LastUnverified == UnverifiedPass.NoTest);
            return;
        }

        if (end.LastReviewFailed)
        {
            ParkUnsatisfiedReview(end, rounds);
            return;
        }

        if (frozenTests.SuspectTestNames(end.Plan, end.Step, end.LastCheckOutput) is { } suspects)
        {
            ParkSuspectTest(end, rounds, suspects);
            return;
        }

        ParkCheckKeptFailing(end, rounds);
    }

    private string DescribeRoundsUsed(StepEndState end)
    {
        int roundsTotal = end.RoundsTotal;
        int attemptsUsed = store.Get(end.Plan.Id)?.Steps.FirstOrDefault(candidate => candidate.Id == end.Step.Id)?.Attempts ?? 0;
        return $"{roundsTotal} round{(roundsTotal == 1 ? string.Empty : "s")} over {attemptsUsed} attempt{(attemptsUsed == 1 ? string.Empty : "s")}";
    }

    // The best round is named so the person reading the park knows what the project was left as.
    private static string BestRoundNote(StepEndState end)
    {
        return end.Best is null
            ? string.Empty
            : $" The project is left as it was after its best round (round {end.Best.Round}, {end.Best.Score.Describe()}).";
    }

    private void ParkNoTestsRan(StepEndState end, string rounds)
    {
        parking.ParkStep(end.Plan, end.Step, $"Its check ran no test after {rounds}.", ParkCause.NoTestsRan,
            reason: $"Step {end.Step.Id} ({end.Step.Title}) was not done: after {rounds} its check still passed without running a single test (the test runner counted only a file, " +
                    "which happens when the test file registers no test), so the check cannot show that the work is done. Retry it, or skip it if the work is already in place.");
    }

    private void ParkNoChange(StepEndState end, string rounds, bool testsOnly)
    {
        parking.ParkStep(end.Plan, end.Step, $"Did not do its work after {rounds}: {(testsOnly ? "no test file it names changed" : "nothing it names changed")}.", ParkCause.NoChange,
            reason: $"Step {end.Step.Id} ({end.Step.Title}) was not done: after {rounds} it still changed {(testsOnly ? "none of the test files it names" : "none of the files it names")}, " +
                    "and its check passes without that, so the check cannot show that the work is done. Retry it, or skip it if the work is already in place.");
    }

    private void ParkUnsatisfiedReview(StepEndState end, string rounds)
    {
        string kept = BestRoundNote(end);
        parking.ParkStep(end.Plan, end.Step, $"Its reviewer was not satisfied after {rounds}.{kept}", ParkCause.Review,
            reason: $"Step {end.Step.Id} ({end.Step.Title}) passed its check but a reviewer that did not write the code still found its requirements unmet after {rounds}: " +
                    $"every rung of the repair ladder had its rounds.{kept} The reviewer's findings are in the run log. Retry it, or skip it if the reviewer is wrong.");
    }

    private void ParkSuspectTest(StepEndState end, string rounds, string suspects)
    {
        string note = $"The model says the fixed test {suspects} is wrong, and the fixed tests still fail: look at the test.";
        parking.ParkStep(end.Plan, end.Step, note, ParkCause.TestSuspect,
            reason: $"Step {end.Step.Id} ({end.Step.Title}) did not pass its check after {rounds}. {note}{BestRoundNote(end)}");
    }

    private void ParkCheckKeptFailing(StepEndState end, string rounds)
    {
        string kept = BestRoundNote(end);
        parking.ParkStep(end.Plan, end.Step, $"Did not pass its check after {rounds}.{kept}", ParkCause.CheckKeptFailing,
            reason: $"Step {end.Step.Id} ({end.Step.Title}) did not pass its check after {rounds}: every rung of the repair ladder had its rounds.{kept}");
    }
}
