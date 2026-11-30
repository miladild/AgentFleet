namespace AgentFleet;

internal sealed partial class StepChecks
{
    private sealed record CheckRun(StepCompletion Result, PlanStep Step, string? ParkReason, string? Note);

    /// <summary>
    /// Runs the step's approved check, and when it fails for a reason that is not the work, repairs that and runs it again
    /// in the same workspace, so the repair costs no round: the environment doctor installs what the project declares
    /// but the machine lacks, and a broken check is audited and replaced when the guard allows. Returns the last run, and
    /// a reason when the step has to stop for the user.
    /// </summary>
    private async Task<CheckRun> RunCheckWithRepairsAsync(
        PlanRecord plan, PlanStep step, int attempt, string tier, int rung, int round, ModelAttemptResult model, CancellationToken cancellationToken)
    {
        if (_options.IsTestsStep(step))
            return new CheckRun(await _tools.TryCompleteStepAsync(plan.Id, step.Id, RunText.Summarize(model.Summary),
                cancellationToken, deferCommit: true, fullCheckOutput: true), step, null, null);

        string? note = null;
        bool blockerNoted = false;
        StepCompletion result = new(false, string.Empty);
        for (int pass = 0; pass < 5; pass++)
        {
            result = await _tools.TryCompleteStepAsync(
                plan.Id, step.Id, RunText.Summarize(model.Summary), cancellationToken, _startingState.FilesToCreate(plan, step), deferCommit: true);
            if (result.Done)
            {
                return new CheckRun(result, step, null, note);
            }

            string output = result.Output ?? result.Message;

            // A missing runtime, a policy refusal or an unavailable worker have their own handling after the check.
            if (EnvironmentProblems.BlockReason(output) is not null)
            {
                return new CheckRun(result, step, null, note);
            }

            plan = _store.Get(plan.Id) ?? plan;
            step = plan.Steps.FirstOrDefault(candidate => candidate.Id == step.Id) ?? step;

            (bool repaired, string? doctorNote) = await _environment.TryRepairEnvironmentAsync(plan, step, attempt, tier, rung, round, model, output, cancellationToken);
            if (doctorNote is not null)
            {
                note = doctorNote;
            }

            if (repaired)
            {
                continue;
            }

            // What the model reported counts only as far as the check's own output says the same.
            bool matches = model.Blocker is { } blocker && CheckDefects.EvidenceMatches(blocker.Evidence, output);
            if (model.Blocker is { } reported && !blockerNoted)
            {
                blockerNoted = true;
                StepEventScope blockerAt = StepEventScope.Of(plan, step, attempt, tier, model, rung, round);
                _store.AddEvent(blockerAt.PlanId, blockerAt.Event(RunEventKind.BlockerReported,
                        $"The model reported {reported.Kind}: {RunText.Summarize(reported.Evidence)}. " +
                        (matches ? "The check's own output says the same, so it counts as a hint." : "The check's own output does not say that, so it was not acted on."))
                    with { Node = model.ModelNode });
            }

            CheckDefect? defect = string.IsNullOrWhiteSpace(step.Verify) ? null : FindDefect(plan, step, output, model.Blocker, matches);
            if (defect is null)
            {
                return new CheckRun(result, step, null, note);
            }

            HealOutcome outcome = await _healer.HealCheckAsync(plan, step, attempt, tier, rung, round, model.Workspace?.Platform, model.ModelNode ?? model.Machine,
                defect, output, model.Blocker, cancellationToken);
            switch (outcome.Kind)
            {
                case HealKind.Healed:
                    plan = _store.Get(plan.Id) ?? plan;
                    step = plan.Steps.First(candidate => candidate.Id == step.Id);
                    continue;
                case HealKind.Park:
                    return new CheckRun(result, step, outcome.Reason, note);
                default:
                    return new CheckRun(result, step, null, note);
            }
        }

        return new CheckRun(result, step, null, note);
    }

    private CheckDefect? FindDefect(PlanRecord plan, PlanStep step, string output, ModelBlocker? blocker, bool blockerMatches)
    {
        if (CheckDefects.FromOutput(step.Verify!, output, plan.WorkingDirectory, plan.Steps) is { } fromOutput)
        {
            return fromOutput;
        }

        IEnumerable<string> earlier = _store.StepEventsSinceRetry(plan.Id, step.Id)
            .Where(runEvent => runEvent.Kind is RunEventKind.CheckFailed or RunEventKind.FinalValidationFailed)
            .Select(runEvent => runEvent.Detail);
        if (CheckDefects.TimedOutTwice(output, earlier) is { } timedOut)
        {
            return timedOut;
        }

        return blocker is { Kind: "check_cannot_pass" } && blockerMatches
            ? new CheckDefect(CheckDefectKind.ReportedByModel, blocker.Evidence)
            : null;
    }
}
