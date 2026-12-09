namespace AgentFleet;

/// <summary>
/// In test-first mode a passing build does not accept a skeleton step whose code files hold no body that throws "not implemented":
/// such a skeleton already does the work, so the tests step after it cannot fail on the missing behaviour. The worker gets one
/// extra round in the same conversation to put the throws back, once per attempt, and that round is not charged to the rung.
/// After it the step is accepted even if nothing changed, and the step-done note names the files, so the rule can never send the
/// step up the ladder or park it.
/// </summary>
internal sealed partial class StepAcceptance
{
    /// <summary>The run-log kind of the one extra round a skeleton step is given for bodies that do the work.</summary>
    private const string SkeletonBodiesRoundKind = "skeleton-bodies";

    /// <summary>The run-log kind written when a skeleton step is accepted with bodies that still do the work.</summary>
    private const string SkeletonBodiesAcceptedKind = "skeleton-bodies-accepted";

    // The skeleton rule runs after the rules above, so a step one of them sent back is looked at on its next passing check.
    private StepCompletion ApplySkeletonRule(AcceptedRound round, StepCompletion result)
    {
        IReadOnlyList<string> working = result.Done ? SkeletonFilesWithoutThrows(round) : [];
        if (working.Count == 0)
        {
            return result;
        }

        string files = string.Join(", ", working);
        if (_store.RoundWritten(round.Plan.Id, round.Step.Id, round.At.Attempt, SkeletonBodiesRoundKind))
        {
            _events.Record(round.At, SkeletonBodiesAcceptedKind,
                $"The skeleton step is accepted, but no body of it throws \"not implemented\" after the extra round: {files}.");
            return result with { Restored = RunText.JoinNotes(result.Restored ?? string.Empty, $"Skeleton bodies still do the work: {files}.") };
        }

        string note = SkeletonBodiesMessage(files);
        _events.Record(round.At, SkeletonBodiesRoundKind,
            $"The build passed, but no body of this skeleton step throws \"not implemented\": {files}. The worker gets one more round before the step is accepted.");
        return new StepCompletion(false, note, note, result.Restored);
    }

    /// <summary>
    /// The code files of a skeleton step, when none of them holds a "not implemented" body; empty otherwise. The rule looks at the
    /// step as a whole, so a types-only file beside stub bodies does not trip it. Empty when the rule does not apply: test-first
    /// off, not a skeleton step, no tests step after it, the final check, a plan without a project folder, or no code file to read.
    /// </summary>
    private IReadOnlyList<string> SkeletonFilesWithoutThrows(AcceptedRound round)
    {
        PlanRecord plan = round.Plan;
        PlanStep step = round.Step;
        if (_options.TestFirst != TestFirstMode.On || round.IsFinalValidation || string.IsNullOrWhiteSpace(plan.WorkingDirectory) ||
            !TestFirst.IsSkeletonStep(step) || !plan.Steps.Any(later => later.Id > step.Id && PlanTestsSteps.IsTestsKind(later)))
        {
            return [];
        }

        string root = plan.WorkingDirectory;
        IEnumerable<string> declared = FleetPlanContext.DeclaredPaths(plan, step)
            .Where(path => !FleetPlanContext.IsPattern(path))
            .Select(path => Path.GetRelativePath(root, path));
        var scanned = new List<string>();
        foreach (string file in declared.Concat(round.ChangedFiles).Select(path => path.Replace('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(IsSkeletonCodeFile))
        {
            if (!File.Exists(Path.Combine(root, file)) || TryReadStart(plan, file) is not { } text)
            {
                continue;
            }

            if (TestFirst.HasNotImplementedBody(text))
            {
                return [];
            }

            scanned.Add(file);
        }

        return scanned;
    }

    // Source code the skeleton owns: not tests, type declarations, lock or generated files, or the fleet and dependency folders.
    private static bool IsSkeletonCodeFile(string file) =>
        TestFirst.IsCodeFile(file) && !TestPaths.IsTestPath(file) && !IncidentalFiles.IsIncidentalFile(file) &&
        !UnlistedFileRules.IsFleetOrDependencyPath(file) && !file.EndsWith(".d.ts", StringComparison.OrdinalIgnoreCase);

    /// <summary>What the worker is told when a skeleton step's bodies do the work instead of throwing "not implemented".</summary>
    private static string SkeletonBodiesMessage(string files) =>
        "This is a skeleton step: its bodies must only throw \"not implemented\", so the tests step after it fails on the missing behaviour. " +
        $"None of {files} throws \"not implemented\". Keep every name, type and signature, and replace each body that does the work with " +
        "a throw of \"not implemented\" (for example `throw new Error(\"not implemented\")`, `throw new NotImplementedException()`, " +
        "`raise NotImplementedError`). A file that only declares types needs no change.";
}
