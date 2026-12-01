namespace AgentFleet;

// Classifies a round (passed, or the kind of failure it hit) and writes the classification into the run log.
internal sealed class RoundRecorder
{
    private readonly FleetPlanStore _store;
    private readonly FleetOptions? _fleet;

    public RoundRecorder(FleetPlanStore store, FleetOptions? fleet)
    {
        _store = store;
        _fleet = fleet;
    }

    public Task<RoundOutcome> RecordClassifiedAsync(
        PlanRecord plan,
        PlanStep step,
        int attempt,
        ModelAttemptResult model,
        string failureOutput,
        bool passed,
        IReadOnlyList<string> changedFiles,
        int? rung = null,
        int? round = null,
        int? durationSeconds = null)
    {
        IReadOnlyList<string> meaningful = StepFileRules.MeaningfulFiles(plan, step, changedFiles);
        int filesChanged = meaningful.Count;
        PlanRecord current = _store.Get(plan.Id) ?? plan;
        FailureRound[] history = (current.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.FailureSignatureSize > 0 &&
                ((runEvent.Kind == RunEventKind.RoundClassified && !string.Equals(runEvent.FailureClass, "Passed", StringComparison.Ordinal)) ||
                 (runEvent.Kind == RunEventKind.RoundRolledBack && string.Equals(runEvent.FailureClass, "RolledBack", StringComparison.Ordinal))))
            .Select(runEvent => new FailureRound(runEvent.FailureSignature, runEvent.FailureSignatureSize ?? 0,
                runEvent.FilesChanged ?? 0, runEvent.EditToolCalled ?? false))
            .ToArray();
        FailureFingerprint signature = passed ? new FailureFingerprint(string.Empty, 0, []) : PlanFailure.FailureSignature(failureOutput);
        FailureClass classification = passed
            ? FailureClass.Unknown
            : model.WorkspaceFailure is not null && model.ReroutableWorkspaceFailure
                ? FailureClass.Infra
                : PlanFailure.Classify(FailureExceptions.Describe(model.FailureException), failureOutput, history, filesChanged, model.EditToolCalled);
        string failureClass = passed ? "Passed" : classification.ToString();
        string files = changedFiles.Count == 0
            ? "0"
            : $"{changedFiles.Count} ({string.Join(", ", changedFiles.Take(5))}{(changedFiles.Count > 5 ? ", ..." : string.Empty)})" +
              (filesChanged == 0 ? ", only lock or generated files, so not counted as progress" : string.Empty);
        string detail = $"Round classified: {failureClass}; signature size: {signature.Size}; files changed: {files}; " +
            $"tool calls: {model.ToolCalls}; edit tool called: {(model.EditToolCalled ? "yes" : "no")}.";
        FleetNodeDefinition? modelDefinition = null;
        if (model.ModelNode is not null && _fleet is not null)
        {
            _fleet.TryGetNode(model.ModelNode, out modelDefinition);
        }

        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RoundClassified, step.Tier,
            node: model.ModelNode ?? model.Machine, detail: detail,
            modelNode: model.ModelNode, workspaceNode: model.Machine,
            failureClass: failureClass, failureSignature: signature.Value, failureSignatureSize: signature.Size,
            filesChanged: changedFiles.Count, toolCalls: model.ToolCalls, editToolCalled: model.EditToolCalled,
            rung: rung, round: round, changedFiles: changedFiles, durationSeconds: durationSeconds,
            model: modelDefinition?.Model, contextCeiling: modelDefinition?.ContextLength,
            loopGuardNotes: model.LoopGuardNotes);
        string? previous = history.LastOrDefault(earlier => !string.IsNullOrWhiteSpace(earlier.Signature))?.Signature;
        return Task.FromResult(new RoundOutcome(classification, signature, previous, changedFiles, meaningful,
            FilesKnown: model.WorkBefore is not null, model.EditToolCalled));
    }
}
