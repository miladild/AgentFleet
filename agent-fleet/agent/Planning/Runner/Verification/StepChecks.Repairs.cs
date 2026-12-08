namespace AgentFleet;

/// <summary>
/// The repair loop behind a step's check: a failure that is not the work is repaired or healed, and the check runs again
/// in the same workspace.
/// </summary>
internal sealed partial class StepChecks
{
    private sealed record CheckRun(StepCompletion Result, PlanStep Step, string? ParkReason, string? Note);

    // The state of the repair loop: the plan and step as the repairs leave them, the last check result, and the notes the run carries.
    private sealed class RepairLoop(PlanRecord plan, PlanStep step)
    {
        public PlanRecord Plan { get; set; } = plan;
        public PlanStep Step { get; set; } = step;
        public StepCompletion Result { get; set; } = new(false, string.Empty);
        public string? Note { get; set; }
        public bool BlockerNoted { get; set; }

        public CheckRun Finish(string? parkReason = null) => new(Result, Step, parkReason, Note);
    }

    /// <summary>
    /// Runs the step's approved check, and when it fails for a reason that is not the work, repairs that and runs it again
    /// in the same workspace, so the repair costs no round: the environment doctor installs what the project declares
    /// but the machine lacks, and a broken check is audited and replaced when the guard allows. Returns the last run, and
    /// a reason when the step has to stop for the user.
    /// </summary>
    private async Task<CheckRun> RunCheckWithRepairsAsync(RepairRound round, CancellationToken cancellationToken)
    {
        StepAttemptSite site = round.Site;
        if (_options.IsTestFirstTestsStep(site.Step))
        {
            return new CheckRun(await _tools.Completion.TryCompleteStepAsync(site.Plan.Id, site.Step.Id, RunText.Summarize(site.Model.Summary),
                cancellationToken, new StepCompletionOptions(DeferCommit: true, FullCheckOutput: true)), site.Step, null, null);
        }

        var loop = new RepairLoop(site.Plan, site.Step);
        for (int pass = 0; pass < 5; pass++)
        {
            if (await RepairPassAsync(round, loop, cancellationToken) is { } stopped)
            {
                return stopped;
            }
        }

        return loop.Finish();
    }

    // One pass: the check runs, and a failure is repaired or healed when that is what it needs. Returns the run when the step stops here, or null to run the check again.
    private async Task<CheckRun?> RepairPassAsync(RepairRound round, RepairLoop loop, CancellationToken cancellationToken)
    {
        StepAttemptSite site = round.Site;
        ModelAttemptResult model = site.Model;
        loop.Result = await _tools.Completion.TryCompleteStepAsync(loop.Plan.Id, loop.Step.Id, RunText.Summarize(model.Summary), cancellationToken,
            new StepCompletionOptions(_startingState.FilesToCreate(loop.Plan, loop.Step), DeferCommit: true, BoundedRunner: HasHung(loop.Plan, loop.Step)));
        if (loop.Result.Done)
        {
            return loop.Finish();
        }

        string output = loop.Result.Output ?? loop.Result.Message;

        // A missing runtime, a policy refusal or an unavailable worker have their own handling after the check.
        if (EnvironmentProblems.BlockReason(output) is not null)
        {
            return loop.Finish();
        }

        loop.Plan = _store.Get(loop.Plan.Id) ?? loop.Plan;
        loop.Step = loop.Plan.Steps.FirstOrDefault(candidate => candidate.Id == loop.Step.Id) ?? loop.Step;
        StepEventScope repairAt = StepEventScope.For(new StepAttempt(loop.Plan, loop.Step, site.Attempt, site.Tier), null, model.Machine, round.Rung, round.Round);
        (bool repaired, string? doctorNote) = await _environment.TryRepairEnvironmentAsync(loop.Plan, loop.Step, repairAt, output, cancellationToken);
        loop.Note = doctorNote ?? loop.Note;
        if (repaired)
        {
            return null;
        }

        NoteReportedBlocker(round, loop, output);
        return await HealOrFinishAsync(round, loop, output, cancellationToken);
    }

    // A check whose failure is a defect of the check itself is healed, and the pass runs again on the healed check. Anything else ends the step's run.
    private async Task<CheckRun?> HealOrFinishAsync(RepairRound round, RepairLoop loop, string output, CancellationToken cancellationToken)
    {
        StepAttemptSite site = round.Site;
        CheckDefect? defect = string.IsNullOrWhiteSpace(loop.Step.Verify) ? null : FindDefect(loop.Plan, loop.Step, output, site.Model.Blocker);
        if (defect is null)
        {
            return loop.Finish();
        }

        ModelAttemptResult model = site.Model;
        HealOutcome outcome = await _healer.HealCheckAsync(new CheckHealer.HealRequest(loop.Plan, loop.Step, site.Attempt, site.Tier, round.Rung,
            round.Round, defect, output, model.Blocker, model.Workspace?.Platform, model.ModelNode ?? model.Machine), cancellationToken);
        if (outcome.Kind != HealKind.Healed)
        {
            return loop.Finish(outcome.Kind == HealKind.Park ? outcome.Reason : null);
        }

        loop.Plan = _store.Get(loop.Plan.Id) ?? loop.Plan;
        loop.Step = loop.Plan.Steps.First(candidate => candidate.Id == loop.Step.Id);
        return null;
    }

    // What the model reported is noted once per step, and only as a hint when the check's own output says the same.
    private void NoteReportedBlocker(RepairRound round, RepairLoop loop, string output)
    {
        if (round.Site.Model.Blocker is not { } reported || loop.BlockerNoted)
        {
            return;
        }

        loop.BlockerNoted = true;
        bool matches = CheckDefects.EvidenceMatches(reported.Evidence, output);
        _store.AddEvent(round.Scope.PlanId, round.Scope.Event(RunEventKind.BlockerReported,
                $"The model reported {reported.Kind}: {RunText.Summarize(reported.Evidence)}. " +
                (matches ? "The check's own output says the same, so it counts as a hint." : "The check's own output does not say that, so it was not acted on."))
            with { Node = round.Site.Model.ModelNode });
    }

    private CheckDefect? FindDefect(PlanRecord plan, PlanStep step, string output, ModelBlocker? blocker)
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

        return blocker is { Kind: "check_cannot_pass" } && CheckDefects.EvidenceMatches(blocker.Evidence, output)
            ? new CheckDefect(CheckDefectKind.ReportedByModel, blocker.Evidence)
            : null;
    }
}
