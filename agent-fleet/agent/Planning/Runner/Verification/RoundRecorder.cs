namespace AgentFleet;

/// <summary>
/// Classifies a round, as passed or as the kind of failure it hit, and writes the classification into the run log.
/// </summary>
internal sealed class RoundRecorder
{
    private readonly IPlanRunLog _store;
    private readonly FleetOptions? _fleet;

    /// <summary>Takes the store, and the fleet options that give the model's definition for the run log.</summary>
    public RoundRecorder(IPlanRunLog store, FleetOptions? fleet)
    {
        _store = store;
        _fleet = fleet;
    }

    /// <summary>
    /// The files the runner removed as test-run leftovers since the step's last classified round. A round that only left such files
    /// changed nothing the step needs, so they do not count as progress.
    /// </summary>
    private static HashSet<string> LeftoversRemovedThisRound(PlanRecord plan, PlanStep step)
    {
        var removed = new HashSet<string>(PathComparison.Comparer);
        foreach (PlanRunEvent runEvent in (plan.Events ?? []).Where(runEvent => runEvent.StepId == step.Id).Reverse())
        {
            if (runEvent.Kind == RunEventKind.RoundClassified)
            {
                break;
            }

            if (runEvent.Kind == RunEventKind.LeftoversRemoved)
            {
                removed.UnionWith((runEvent.ChangedFiles ?? []).Select(Slash));
            }
        }

        return removed;
    }

    private static string Slash(string path) => path.Replace('\\', '/');

    /// <summary>
    /// Classifies one round's outcome, writes it to the run log and returns it for the repair ladder. A passed round is
    /// not classified as a failure.
    /// </summary>
    public Task<RoundOutcome> RecordClassifiedAsync(PlanRecord plan, PlanStep step, int attempt, ModelAttemptResult model, RoundReport report)
    {
        var (failureOutput, passed, changedFiles, position, brokenTests) = report;
        var (rung, round, durationSeconds) = position;
        PlanRecord current = _store.Get(plan.Id) ?? plan;
        HashSet<string> removed = LeftoversRemovedThisRound(current, step);
        IReadOnlyList<string> meaningful = StepFileRules.MeaningfulFiles(plan, step, changedFiles.Where(file => !removed.Contains(Slash(file))));
        int filesChanged = meaningful.Count;
        FailureRound[] history = [.. (current.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.FailureSignatureSize > 0 &&
                ((runEvent.Kind == RunEventKind.RoundClassified && !string.Equals(runEvent.FailureClass, "Passed", StringComparison.Ordinal)) ||
                 (runEvent.Kind == RunEventKind.RoundRolledBack && string.Equals(runEvent.FailureClass, "RolledBack", StringComparison.Ordinal))))
            .Select(runEvent => new FailureRound(runEvent.FailureSignature, runEvent.FailureSignatureSize ?? 0,
                runEvent.FilesChanged ?? 0, runEvent.EditToolCalled ?? false))];
        FailureFingerprint signature = passed ? new FailureFingerprint(string.Empty, 0, []) : PlanFailure.FailureSignature(failureOutput);
        FailureClass classification = passed
            ? FailureClass.Unknown
            : model.WorkspaceFailure is not null && model.ReroutableWorkspaceFailure
                ? FailureClass.Infra
                : PlanFailure.Classify(FailureExceptions.Describe(model.FailureException), failureOutput, history, filesChanged, model.EditToolCalled);
        int broken = brokenTests?.Count ?? 0;
        if (classification == FailureClass.CodeProgress && broken > 0)
        {
            classification = FailureClass.Regression;
        }

        string failureClass = passed ? "Passed" : classification.ToString();
        string files = changedFiles.Count == 0
            ? "0"
            : $"{changedFiles.Count} ({string.Join(", ", changedFiles.Take(5))}{(changedFiles.Count > 5 ? ", ..." : string.Empty)})" +
              (filesChanged == 0 ? ", only lock or generated files, so not counted as progress" : string.Empty);
        string detail = $"Round classified: {failureClass}; signature size: {signature.Size}; {(broken > 0 ? $"tests broken that passed before: {broken}; " : string.Empty)}files changed: {files}; " +
            $"tool calls: {model.ToolCalls}; edit tool called: {(model.EditToolCalled ? "yes" : "no")}.";
        FleetNodeDefinition? modelDefinition = null;
        if (model.ModelNode is not null && _fleet is not null)
        {
            _fleet.TryGetNode(model.ModelNode, out modelDefinition);
        }

        _store.AddEvent(plan.Id,
            RunEvents.ForStep(step.Id, attempt, step.Tier, RunEventKind.RoundClassified, detail)
                with { Node = model.ModelNode ?? model.Machine, ModelNode = model.ModelNode, WorkspaceNode = model.Machine, FailureClass = failureClass, FailureSignature = signature.Value, FailureSignatureSize = signature.Size, FilesChanged = changedFiles.Count, ToolCalls = model.ToolCalls, EditToolCalled = model.EditToolCalled, Rung = rung, Round = round, ChangedFiles = changedFiles, DurationSeconds = durationSeconds, Model = modelDefinition?.Model, ContextCeiling = modelDefinition?.ContextLength, LoopGuardNotes = model.LoopGuardNotes, BrokenTests = broken > 0 ? broken : null });
        string? previous = history.LastOrDefault(earlier => !string.IsNullOrWhiteSpace(earlier.Signature))?.Signature;
        return Task.FromResult(new RoundOutcome(classification, signature, previous, changedFiles, meaningful,
            FilesKnown: model.WorkBefore is not null, model.EditToolCalled));
    }
}
