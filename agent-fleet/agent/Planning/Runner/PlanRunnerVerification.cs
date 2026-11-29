using System.Text.RegularExpressions;
using Renci.SshNet.Common;

namespace AgentFleet;

// Whether a passed check proves anything, and what a round changed.
internal sealed partial class PlanRunner
{
    // A package manager's lock file or a build cache rewritten as a side effect is not progress on the step.
    private IReadOnlyList<string> MeaningfulFiles(PlanRecord plan, PlanStep step, IEnumerable<string> changedFiles) =>
        changedFiles.Where(file => !RepairLadder.IsNotProgress(file) || StepNames(plan, step, file)).ToArray();

    private const string UnverifiedNoChange = "no-change";

    private const string UnverifiedNoTest = "no-test";

    private const string UnverifiedNoTestsRan = "no-tests-ran";

    /// <summary>
    /// Why a passing check does not show that the step's work is done, or null when it does. First: the step names files to
    /// change and no round of it (this one or an earlier one, also before a retry) changed any, so the check passes on the
    /// project as it was. Then: the step names test files and none of them changed in any round, so the check can only be
    /// running the tests as they were, which say nothing about the new work. The last step of a longer plan is left out: it
    /// is the whole-project check, and its files are only the ones it may touch to fix what that check finds.
    /// </summary>
    private string? UnverifiedPassReason(PlanRecord plan, PlanStep step, ModelAttemptResult model, IReadOnlyList<string> changedFiles, bool isFinalValidation,
        string? checkOutput)
    {
        // A check that ran no test says nothing about the work, whatever the step names (see CheckVacuity).
        if (CheckVacuity.NoTestsRan(checkOutput))
        {
            return UnverifiedNoTestsRan;
        }

        if (step.Files.Count == 0 || (isFinalValidation && plan.Steps.Count > 1))
        {
            return null;
        }

        IReadOnlyList<string> meaningful = MeaningfulFiles(plan, step, changedFiles);
        PlanRunEvent[] earlier = (_store.Get(plan.Id)?.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Kind == RunEventKind.RoundClassified).ToArray();

        // An edit tool call counts as a change even where git saw none (the same content written again is rare, and a
        // project that git cannot read has no other sign); where git cannot tell, a model that ran tools may have edited
        // through a shell command, so only a round with no tool call at all is held to account. Rounds before this one (and
        // before a retry) may have made the changes that this round's check now passes on.
        bool edited = model.EditToolCalled || (model.WorkBefore is not null && meaningful.Count > 0) ||
                      earlier.Any(runEvent => runEvent.EditToolCalled == true ||
                          (runEvent.ChangedFiles is { } files ? MeaningfulFiles(plan, step, files).Count > 0 : (runEvent.FilesChanged ?? 0) > 0));
        if (!edited && !(model.WorkBefore is null && model.ToolCalls > 0))
        {
            return UnverifiedNoChange;
        }

        // The test files the step names must change too, where git can say what changed.
        if (model.WorkBefore is not null && step.Files.Any(IsTestPath))
        {
            bool testChanged = meaningful
                .Concat(earlier.SelectMany(runEvent => runEvent.ChangedFiles ?? []))
                .Any(file => IsTestPath(file) && StepNames(plan, step, file));
            if (!testChanged)
            {
                return UnverifiedNoTest;
            }
        }

        return null;
    }

    // A test file by where it lives or how it is named (tests/, __tests__, foo.test.ts, foo_spec.rb, FooTests.cs, test_foo.py).
    internal static bool IsTestPath(string path) => TestPath().IsMatch(path.Replace('\\', '/'));

    [GeneratedRegex(@"(^|/)(tests?|__tests__|specs?)(/|$)|[._-](test|spec)s?\.[^/.]+$|(?-i:[a-z0-9](Test|Tests|Spec)\.[^/.]+$)|(^|/)test[_-][^/]*$", RegexOptions.IgnoreCase)]
    private static partial Regex TestPath();

    private static string UnverifiedPassMessage(PlanStep step, string reason) => reason == UnverifiedNoTestsRan
        ? "Not accepted: the check passed, but it ran no test. The test runner counted only a file as a test, which happens when the test file does not " +
          "register any test with it: a script that prints its results does not fail when a result is wrong. Write the tests as test('name', () => { ... }) " +
          "(or it(...)) from the test runner the project uses, each asserting with its assert module, in the test file the step names, and make the whole check pass."
        : reason == UnverifiedNoTest
            ? $"Not accepted: this step names test files ({string.Join(", ", step.Files.Where(IsTestPath).Take(6))}), but none of them was changed. " +
          "Its check passes on the tests as they were, so it cannot show that the new work behaves as the step asks. " +
          "Add or extend a test in one of those files that fails without your change and passes with it, and make the whole check pass."
        : $"Not accepted: this step names files to change ({string.Join(", ", step.Files.Take(6))}), but nothing was changed in them or anywhere else, " +
          "and its check already passes on the project as it was, so the check cannot show that the work is done. " +
          "Do the work the step describes. Where the step names a test file, add or extend a test there that fails without your change and passes with it.";

    private Task<RoundOutcome> RecordRoundClassifiedAsync(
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
        IReadOnlyList<string> meaningful = MeaningfulFiles(plan, step, changedFiles);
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
                : PlanFailure.Classify(model.FailureException, failureOutput, history, filesChanged, model.EditToolCalled);
        string failureClass = passed ? "Passed" : classification.ToString();
        string files = changedFiles.Count == 0
            ? "0"
            : $"{changedFiles.Count} ({string.Join(", ", changedFiles.Take(5))}{(changedFiles.Count > 5 ? ", ..." : string.Empty)})" +
              (filesChanged == 0 ? ", only lock or generated files, so not counted as progress" : string.Empty);
        string detail = $"Round classified: {failureClass}; signature size: {signature.Size}; files changed: {files}; " +
            $"tool calls: {model.ToolCalls}; edit tool called: {(model.EditToolCalled ? "yes" : "no")}.";
        FleetNodeDefinition? modelDefinition = null;
        if (model.ModelNode is not null && _fleetOptions is not null)
        {
            _fleetOptions.TryGetNode(model.ModelNode, out modelDefinition);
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

    /// <summary>The project files a model call changed (paths inside the project) and the project as it stands after it.</summary>
    /// <param name="After">The changed and new files now, for a checkpoint; null when git could not tell.</param>
    private sealed record WorkChange(IReadOnlyList<string> Files, PlanTools.WorkSnapshot? After);

    // The files git sees as changed or new before the call against the same files after it, and the ones it deleted. Empty
    // when git could not tell (see PlanTools.SnapshotWorkAsync).
    private async Task<WorkChange> ChangedFilesSinceAsync(PlanRecord plan, PlanTools.WorkSnapshot? before, CancellationToken cancellationToken)
    {
        if (before is null) return new WorkChange([], null);
        PlanRecord fresh = _store.Get(plan.Id) ?? plan;
        PlanTools.WorkSnapshot? after = await _tools.SnapshotWorkAsync(fresh, cancellationToken);
        if (after is null) return new WorkChange([], null);

        StringComparer comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        string[] paths = before.Files.Keys.Concat(after.Files.Keys).Distinct(comparer).ToArray();
        string[] files = paths
            .Where(path =>
                !before.Files.TryGetValue(path, out byte[]? previous) ||
                !after.Files.TryGetValue(path, out byte[]? current) ||
                !previous.AsSpan().SequenceEqual(current))
            .Concat(after.Deleted.Where(path => !before.Deleted.Contains(path)))
            .Distinct(comparer)
            .Select(path => string.IsNullOrWhiteSpace(fresh.WorkingDirectory)
                ? path
                : Path.GetRelativePath(fresh.WorkingDirectory, path).Replace('\\', '/'))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new WorkChange(files, after);
    }

    private int CountClassifiedRounds(string planId, int stepId, FailureClass failureClass)
    {
        PlanRunEvent[] events = (_store.Get(planId)?.Events ?? []).ToArray();
        return events.Skip(RetryBoundary(events, stepId) + 1).Count(runEvent => runEvent.StepId == stepId &&
            runEvent.Kind == RunEventKind.RoundClassified &&
            string.Equals(runEvent.FailureClass, failureClass.ToString(), StringComparison.Ordinal));
    }

    private int CountWaitingEvents(string planId, int stepId)
    {
        PlanRunEvent[] events = (_store.Get(planId)?.Events ?? []).ToArray();
        return events.Skip(RetryBoundary(events, stepId) + 1).Count(runEvent => runEvent.StepId == stepId && runEvent.Kind == RunEventKind.Waiting);
    }
}
