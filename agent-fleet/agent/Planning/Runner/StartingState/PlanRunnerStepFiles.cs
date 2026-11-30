using Microsoft.Agents.AI;
using Renci.SshNet.Common;

namespace AgentFleet;

// A step's files: what it must create, what it left behind and what the model is shown of them.
internal sealed partial class PlanRunner
{
    // The starting state of a step (see StepBaselines): the files the project held, the text of the files it lists, the files it
    // must create and the work snapshot. It is recorded once, before the step's first model call, and kept on disk until the step is
    // done, so a retry, a re-approval or a restart reads the same state. Nothing is walked when a state is already recorded.
    private void RecordStartingState(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine, string? modelMachine,
        int rung, int round, PlanTools.WorkSnapshot? work)
    {
        BaselineRecording? recording = _baselines.Ensure(plan, step, () => TakeStartingState(plan, step, work));
        WriteBaselineEvents(plan, step, attempt, tier, machine, modelMachine, rung, round, recording);
    }

    // A step that starts again after it stopped: its starting state is kept, or taken again when the project changed while the step
    // was stopped (see StepBaselines.EnterAsync). It runs before the step writes anything into the project. Nothing is taken again
    // with the files the step had to create changed: they are carried over.
    private async Task EnterStepAsync(PlanRecord plan, PlanStep step, int attempt, CancellationToken cancellationToken)
    {
        BaselineRecording? recording = await _baselines.EnterAsync(plan, step, async carried =>
        {
            PlanTools.WorkSnapshot? work = await _tools.SnapshotWorkAsync(plan, cancellationToken);
            return TakeStartingState(plan, step, work) with { FilesToCreate = carried };
        });
        WriteBaselineEvents(plan, step, attempt, step.Tier, machine: null, modelMachine: null, rung: null, round: null, recording);
    }

    // Marks a step that stopped (see StepBaselines.Leave). It runs in finally blocks, so a failure to read or write the store is logged
    // and not thrown: the step's own outcome is what the caller reports.
    private void LeaveStep(string planId, int stepId)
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(exception, "The starting state of plan {PlanId} step {StepId} could not be marked as stopped.", planId, stepId);
        }
    }

    private void WriteBaselineEvents(PlanRecord plan, PlanStep step, int attempt, string tier, string? machine, string? modelMachine,
        int? rung, int? round, BaselineRecording? recording)
    {
        if (recording is null)
        {
            return;
        }

        StepBaseline baseline = recording.Baseline;
        if (recording.RetakenReason is { } reason)
        {
            _store.AddEvent(plan.Id, step.Id, attempt, StepBaselineRetakenEvent, tier, machine,
                $"Recorded the step's starting state again: {reason}.", modelNode: modelMachine, workspaceNode: machine, rung: rung, round: round);
        }
        else
        {
            _store.AddEvent(plan.Id, step.Id, attempt, StepBaselineTakenEvent, tier, machine,
                $"Recorded the project as it was before this step: {baseline.FilesAtStart.Count} file(s), " +
                $"{baseline.FilesToCreate.Count} file(s) the step must create, " +
                (baseline.Work is null ? "no git work snapshot." : "git work snapshot taken."),
                modelNode: modelMachine, workspaceNode: machine, rung: rung, round: round);
        }

        if (!recording.Saved)
        {
            _store.AddEvent(plan.Id, step.Id, attempt, StepBaselineUnsavedEvent, tier, machine,
                "The step's starting state could not be saved, so it is kept only until the backend restarts.",
                modelNode: modelMachine, workspaceNode: machine, rung: rung, round: round);
        }
    }

    private StepBaseline TakeStartingState(PlanRecord plan, PlanStep step, PlanTools.WorkSnapshot? work)
    {
        HashSet<string> filesAtStart = FleetPlanContext.SnapshotFiles(plan.WorkingDirectory);
        IReadOnlyDictionary<string, string> contentAtStart = _options.Harness.EnableContextPacket
            ? RepairPacket.ReadStepFiles(plan, step)
            : new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        // The files a step names that do not exist now: it is expected to create them, and is not done until they exist.
        // Without a project folder on disk there is nothing to check against (and nowhere the model could create files).
        string[] filesToCreate = !string.IsNullOrWhiteSpace(plan.WorkingDirectory) && Directory.Exists(plan.WorkingDirectory)
            ? FleetPlanContext.DeclaredPaths(plan, step).Where(path => !FleetPlanContext.DeclaredExists(path)).ToArray()
            : [];
        return new StepBaseline(StepBaselines.FingerprintOf(step), _clock.UtcNow(), filesAtStart, contentAtStart, filesToCreate, work);
    }

    // Files a step created that no step of the plan names. Small models leave scratch files behind ("test-slug.js"
    // next to the real test) and a check such as `node --test` then picks them up. Reported, never deleted: the
    // fleet does not remove files it did not write.
    // The notes name the first ten; the extra round for unnamed files asks for all of them, so it can say how many more there are.
    private string[] StrayFiles(PlanRecord plan, PlanStep step, int limit = 10)
    {
        if (_baselines.FilesAtStart(plan, step) is not { } before || before.Count == 0 && !Directory.Exists(plan.WorkingDirectory ?? string.Empty))
        {
            return [];
        }

        // A step that names a folder ("test/") or a pattern ("test/*.test.ts") names what it puts there.
        string[] named = plan.Steps.SelectMany(other => FleetPlanContext.DeclaredPaths(plan, other)).ToArray();
        string root = plan.WorkingDirectory ?? string.Empty;
        return FleetPlanContext.SnapshotFiles(plan.WorkingDirectory)
            .Where(file => !before.Contains(file) && !named.Any(declared => FleetPlanContext.Names(declared, file)))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .Select(file => Path.GetRelativePath(root, file))
            .ToArray();
    }

    internal static string JoinNotes(string first, string? second) =>
        string.IsNullOrWhiteSpace(second) ? first : string.IsNullOrWhiteSpace(first) ? second : $"{first} {second}";

    private string StepDoneDetail(PlanRecord plan, PlanStep step, int attempt, string? restored, bool allowReview = true)
    {
        PlanEvidence evidence = allowReview && HasPassedReview(_store.Get(plan.Id)!, step.Id, attempt)
            ? PlanEvidence.SecondOpinionAgreed
            : PlanEvidence.OwnCheckOnly;
        _store.Update(plan.Id, current => current with
        {
            Steps = current.Steps
                .Select(candidate => candidate.Id == step.Id ? candidate with { Evidence = evidence } : candidate)
                .ToArray()
        });
        return JoinNotes(JoinNotes(JoinNotes(StrayDetail(plan, step), _acceptance.LeftoversDetail(plan, step)), restored), PlanEvidenceRules.Detail(evidence));
    }

    private static bool HasPassedReview(PlanRecord plan, int stepId, int attempt) =>
        plan.Events?.Any(e => e.Kind == RunEventKind.StepReview && e.StepId == stepId &&
            e.Attempt == attempt && e.FailureClass == "Passed") == true;

    private string StrayDetail(PlanRecord plan, PlanStep step)
    {
        string[] strays = StrayFiles(plan, step);
        return strays.Length == 0 ? string.Empty : $"Also created files the plan does not name: {string.Join(", ", strays)}.";
    }

    private string WithStrayNote(PlanRecord plan, PlanStep step, string failure)
    {
        string[] strays = StrayFiles(plan, step);
        return strays.Length == 0
            ? failure
            : failure + $"\n\nNote: this step also created files that the plan does not name: {string.Join(", ", strays)}. " +
              "If they are leftovers from experiments, delete them (a check can pick them up); if they are needed, keep them.";
    }

    private IReadOnlyList<string>? FilesToCreate(PlanRecord plan, PlanStep step) => _baselines.FilesToCreate(plan, step);

}
