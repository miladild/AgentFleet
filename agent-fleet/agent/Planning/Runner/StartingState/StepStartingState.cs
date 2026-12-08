namespace AgentFleet;

/// <summary>
/// A step's starting state and its files: what the runner records before a step's first model call (see StepBaselines), the run-log
/// events about it, the files the step must create, and the notes that say which files it left behind or finished with.
/// </summary>
internal sealed partial class StepStartingState
{
    /// <summary>The run-log kind written when a step's starting state is recorded for the first time.</summary>
    internal const string StepBaselineTakenEvent = "step-baseline-taken";

    /// <summary>The run-log kind written when a stored starting state was unusable and is recorded again; the detail gives the reason.</summary>
    internal const string StepBaselineRetakenEvent = "step-baseline-retaken";

    /// <summary>The run-log kind written when a step's starting state could not be saved to disk.</summary>
    internal const string StepBaselineUnsavedEvent = "step-baseline-unsaved";

    private readonly IPlanRunStore _store;
    private readonly PlanWorkSnapshots _snapshots;
    private readonly ILogger _logger;
    private readonly PlanRunnerOptions _options;
    private readonly PlanRunnerClock _clock;
    private readonly StepBaselines _baselines;
    private readonly Func<PlanRecord, PlanStep, string> _leftoversDetail;

    /// <summary>
    /// Creates the starting-state recorder over the run's core, its starting-state store and the acceptance checks' note on the files a step's check runs removed.
    /// </summary>
    public StepStartingState(PlanRunnerCore core, StepBaselines baselines, Func<PlanRecord, PlanStep, string> leftoversDetail)
    {
        _store = core.Store;
        _snapshots = core.Tools.Snapshots;
        _logger = core.Logger;
        _options = core.Options;
        _clock = core.Clock;
        _baselines = baselines;
        _leftoversDetail = leftoversDetail;
    }

    /// <summary>
    /// Records the step's starting state (see StepBaselines): the files the project held, the text of the files it lists, the files it
    /// must create and the work snapshot. It is recorded once, before the step's first model call, and kept on disk until the step is
    /// done, so a retry, a re-approval or a restart reads the same state. Nothing is walked when a state is already recorded.
    /// </summary>
    internal void RecordStartingState(StepAttempt stepAttempt, AttemptPlacement placement, WorkSnapshot? work)
    {
        (PlanRecord plan, PlanStep step, _, _) = stepAttempt;
        BaselineRecording? recording = _baselines.Ensure(plan, step, () => TakeStartingState(plan, step, work));
        WriteBaselineEvents(stepAttempt, placement, recording);
    }

    /// <summary>
    /// Handles a step that starts again after it stopped: its starting state is kept, or taken again when the project changed while the
    /// step was stopped (see StepBaselines.EnterAsync). It runs before the step writes anything into the project. Nothing is taken again
    /// with the files the step had to create changed: they are carried over.
    /// </summary>
    internal async Task EnterStepAsync(PlanRecord plan, PlanStep step, int attempt, CancellationToken cancellationToken)
    {
        BaselineRecording? recording = await _baselines.EnterAsync(plan, step, async carried =>
        {
            WorkSnapshot? work = await _snapshots.SnapshotWorkAsync(plan, cancellationToken);
            return TakeStartingState(plan, step, work) with { FilesToCreate = carried };
        });
        WriteBaselineEvents(new StepAttempt(plan, step, attempt, step.Tier), new AttemptPlacement(null, null, null, null), recording);
    }

    /// <summary>
    /// Marks a step that stopped (see StepBaselines.Leave). It runs in finally blocks, so a failure to read or write the store is logged
    /// and not thrown: the step's own outcome is what the caller reports.
    /// </summary>
    internal void LeaveStep(string planId, int stepId)
    {
        try
        {
            PlanRecord? current = _store.Get(planId);
            PlanStep? currentStep = current?.Steps.FirstOrDefault(candidate => candidate.Id == stepId);
            if (current is null || currentStep is null || currentStep.IsDone)
            {
                return;
            }

            _baselines.Leave(current, currentStep);
        }
        catch (Exception exception) when (FileErrors.IsExpectedOrJson(exception))
        {
            _logger.LogWarning(exception, "The starting state of plan {PlanId} step {StepId} could not be marked as stopped.", planId, stepId);
        }
    }

    private void WriteBaselineEvents(StepAttempt stepAttempt, AttemptPlacement placement, BaselineRecording? recording)
    {
        if (recording is null)
        {
            return;
        }

        (PlanRecord plan, PlanStep step, int attempt, string tier) = stepAttempt;
        (string? machine, string? modelMachine, int? rung, int? round) = placement;
        StepBaseline baseline = recording.Baseline;
        if (recording.RetakenReason is { } reason)
        {
            _store.AddEvent(plan.Id,
                RunEvents.ForStep(step.Id, attempt, tier, StepBaselineRetakenEvent, $"Recorded the step's starting state again: {reason}.")
                    with { Node = machine, ModelNode = modelMachine, WorkspaceNode = machine, Rung = rung, Round = round });
        }
        else
        {
            _store.AddEvent(plan.Id, RunEvents.ForStep(step.Id, attempt, tier, StepBaselineTakenEvent, $"Recorded the project as it was before this step: {baseline.FilesAtStart.Count} file(s), " +
                $"{baseline.FilesToCreate.Count} file(s) the step must create, " +
                (baseline.Work is null ? "no git work snapshot." : "git work snapshot taken.")) with { Node = machine, ModelNode = modelMachine, WorkspaceNode = machine, Rung = rung, Round = round });
        }

        if (!recording.Saved)
        {
            _store.AddEvent(plan.Id,
                RunEvents.ForStep(step.Id, attempt, tier, StepBaselineUnsavedEvent, "The step's starting state could not be saved, so it is kept only until the backend restarts.")
                    with { Node = machine, ModelNode = modelMachine, WorkspaceNode = machine, Rung = rung, Round = round });
        }
    }

    private StepBaseline TakeStartingState(PlanRecord plan, PlanStep step, WorkSnapshot? work)
    {
        HashSet<string> filesAtStart = FleetPlanContext.SnapshotFiles(plan.WorkingDirectory);
        IReadOnlyDictionary<string, string> contentAtStart = _options.Harness.EnableContextPacket
            ? RepairPacket.ReadStepFiles(plan, step)
            : new Dictionary<string, string>(PathComparison.Comparer);
        // The files a step names that do not exist now: it is expected to create them, and is not done until they exist.
        // Without a project folder on disk there is nothing to check against (and nowhere the model could create files).
        string[] filesToCreate = !string.IsNullOrWhiteSpace(plan.WorkingDirectory) && Directory.Exists(plan.WorkingDirectory)
            ? [.. FleetPlanContext.DeclaredPaths(plan, step).Where(path => !FleetPlanContext.DeclaredExists(path))]
            : [];
        return new StepBaseline(StepBaselines.FingerprintOf(step), _clock.UtcNow(), filesAtStart, contentAtStart, filesToCreate, work);
    }

    /// <summary>
    /// Sets the step's evidence from its review, and returns the note its done event carries: files the step created that the plan does
    /// not name, leftover files, the restored note when one is given, and the evidence rule.
    /// </summary>
    internal string StepDoneDetail(PlanRecord plan, PlanStep step, int attempt, string? restored, bool allowReview = true)
    {
        PlanEvidence evidence = allowReview && PlanEvidenceRules.ReviewPassedIn(_store.Get(plan.Id)!, step.Id, attempt)
            ? PlanEvidence.SecondOpinionAgreed
            : PlanEvidence.OwnCheckOnly;
        _store.Update(plan.Id, current => current with
        {
            Steps = [.. current.Steps.Select(candidate => candidate.Id == step.Id ? candidate with { Evidence = evidence } : candidate)]
        });
        return RunText.JoinNotes(RunText.JoinNotes(RunText.JoinNotes(StrayDetail(plan, step), _leftoversDetail(plan, step)), restored), PlanEvidenceRules.Detail(evidence));
    }

    /// <summary>The files the step must create, from its starting state, or null when none is recorded.</summary>
    internal IReadOnlyList<string>? FilesToCreate(PlanRecord plan, PlanStep step) => _baselines.FilesToCreate(plan, step);

    private string StrayDetail(PlanRecord plan, PlanStep step)
    {
        string[] strays = _baselines.StrayFiles(plan, step);
        return strays.Length == 0 ? string.Empty : $"Also created files the plan does not name: {string.Join(", ", strays)}.";
    }

    /// <summary>
    /// Adds a note to a failure message when the step created files the plan does not name; the failure is returned as it is otherwise.
    /// </summary>
    internal string WithStrayNote(PlanRecord plan, PlanStep step, string failure)
    {
        string[] strays = _baselines.StrayFiles(plan, step);
        return strays.Length == 0
            ? failure
            : failure + $"\n\nNote: this step also created files that the plan does not name: {string.Join(", ", strays)}. " +
              "If they are leftovers from experiments, delete them (a check can pick them up); if they are needed, keep them.";
    }
}
