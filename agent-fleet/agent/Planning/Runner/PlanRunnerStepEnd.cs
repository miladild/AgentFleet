namespace AgentFleet;

// How a step that did not get done is parked.
internal sealed partial class PlanRunner
{
    /// <summary>Parks a step whose rounds are used up, saying why: no test ran, no work done, the review or the check.</summary>
    private void ParkExhaustedStep(PlanRecord plan, PlanStep step, int roundsTotal, StepCheckpoint? best, string? lastUnverified,
        bool lastReviewFailed, string? lastCheckOutput)
    {
        int attemptsUsed = _store.Get(plan.Id)?.Steps.FirstOrDefault(candidate => candidate.Id == step.Id)?.Attempts ?? 0;
        string rounds = $"{roundsTotal} round{(roundsTotal == 1 ? string.Empty : "s")} over {attemptsUsed} attempt{(attemptsUsed == 1 ? string.Empty : "s")}";
        string kept = best is null
            ? string.Empty
            : $" The project is left as it was after its best round (round {best.Round}, {best.Score.Describe()}).";
        if (lastUnverified == UnverifiedNoTestsRan)
        {
            ParkStep(plan, step, $"Its check ran no test after {rounds}.", "no-tests-ran",
                reason: $"Step {step.Id} ({step.Title}) was not done: after {rounds} its check still passed without running a single test (the test runner counted only a file, " +
                        "which happens when the test file registers no test), so the check cannot show that the work is done. Retry it, or skip it if the work is already in place.");
            return;
        }

        if (lastUnverified is not null)
        {
            bool testsOnly = lastUnverified == UnverifiedNoTest;
            ParkStep(plan, step, $"Did not do its work after {rounds}: {(testsOnly ? "no test file it names changed" : "nothing it names changed")}.", "no-change",
                reason: $"Step {step.Id} ({step.Title}) was not done: after {rounds} it still changed {(testsOnly ? "none of the test files it names" : "none of the files it names")}, " +
                        "and its check passes without that, so the check cannot show that the work is done. Retry it, or skip it if the work is already in place.");
            return;
        }

        if (lastReviewFailed)
        {
            ParkStep(plan, step, $"Its reviewer was not satisfied after {rounds}.{kept}", "review",
                reason: $"Step {step.Id} ({step.Title}) passed its check but a reviewer that did not write the code still found its requirements unmet after {rounds}: " +
                        $"every rung of the repair ladder had its rounds.{kept} The reviewer's findings are in the run log. Retry it, or skip it if the reviewer is wrong.");
            return;
        }

        if (SuspectTestNames(plan, step, lastCheckOutput) is { } suspects)
        {
            string note = $"The model says the fixed test {suspects} is wrong, and the fixed tests still fail: look at the test.";
            ParkStep(plan, step, note, "test-suspect",
                reason: $"Step {step.Id} ({step.Title}) did not pass its check after {rounds}. {note}{kept}");
            return;
        }

        ParkStep(plan, step, $"Did not pass its check after {rounds}.{kept}", "check-kept-failing",
            reason: $"Step {step.Id} ({step.Title}) did not pass its check after {rounds}: every rung of the repair ladder had its rounds.{kept}");
    }

    /// <summary>What the next round is told about a failed one: the check output, with the notes and hints that apply.</summary>
    private string ComposeRoundFailure(PlanRecord plan, PlanStep step, StepCompletion result, List<string> restoredNow,
        string? checkNote, string? typecheckNote)
    {
        string lastFailure = WithStrayNote(plan, step, result.Output ?? result.Message);
        if (restoredNow.Count > 0) lastFailure = $"{RestoredNote(restoredNow)}\n\n{lastFailure}";
        if (checkNote is not null)
        {
            lastFailure = $"{lastFailure}\n\n{checkNote}";
        }
        if (typecheckNote is not null && !result.Done)
        {
            lastFailure = $"{lastFailure}\n\n{typecheckNote}";
        }
        if (!result.Done && FailureHints.For(result.Output ?? result.Message, plan.WorkingDirectory) is { } failureHint)
        {
            lastFailure = $"{lastFailure}\n\n{failureHint}";
        }

        return lastFailure;
    }

    /// <summary>Marks a step done and writes down the check that passed.</summary>
    private void RecordPassedStep(PlanRecord plan, PlanStep step, int attempt, string tier, ModelAttemptResult model, int rung, int round,
        StepCompletion result, bool isFinalValidation, bool checkTimedOut, double checkSeconds, long? verification)
    {
        _tools.CommitStepDone(plan.Id, step.Id, Summarize(model.Summary));
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.CheckPassed, tier,
            node: model.ModelNode ?? model.Machine,
            detail: IsTestsStep(step) ? $"`{step.Verify}` failed on the new tests as required." : isFinalValidation ? $"Final validation passed: `{step.Verify}`." : $"`{step.Verify}` passed.",
            modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round,
            outcomeClass: CheckOutcomeName(result, checkTimedOut), seconds: checkSeconds);
        if (isFinalValidation)
        {
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.FinalValidationPassed, tier,
                node: model.ModelNode ?? model.Machine, detail: $"`{step.Verify}` passed on the final synced checkout.",
                modelNode: model.ModelNode, workspaceNode: model.Machine, rung: rung, round: round);
        }
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.StepDone, tier,
            detail: StepDoneDetail(plan, step, attempt, result.Restored));
        RecordStepDone(plan, step, verification, model.ModelNode ?? model.Machine);
        // After the step-done note: the note reads the stray files from the starting state.
        _baselines.Forget(plan.Id, step.Id);
    }
}
