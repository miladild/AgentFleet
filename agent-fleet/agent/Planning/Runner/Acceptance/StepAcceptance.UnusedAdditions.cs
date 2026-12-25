namespace AgentFleet;

/// <summary>
/// A passing check does not accept a step at once when it added a function, a variable or a page id that nothing uses (see
/// UnusedAdditionRules). The worker gets one extra round in the same conversation to connect the part or take it out, once per attempt,
/// and that round is not charged to the rung. After it the step is accepted even if the names are still there, and the step-done note
/// names them, so the rule can never send the step up the ladder or park it.
/// </summary>
internal sealed partial class StepAcceptance
{
    /// <summary>The run-log kind of the one extra round a passing step is given for the parts that nothing uses.</summary>
    private const string UnusedAdditionsRoundKind = "unused-additions";

    private const int UnusedAdditionsShown = 6;

    private async Task<StepCompletion> ApplyUnusedAdditionsRuleAsync(AcceptedRound round, StepCompletion result, CancellationToken cancellationToken)
    {
        IReadOnlyList<UnusedAdditionRules.UnusedAddition> unused = result.Done ? await UnusedAdditionsAsync(round, cancellationToken) : [];
        if (unused.Count == 0)
        {
            return result;
        }

        string names = string.Join(", ", unused.Take(UnusedAdditionsShown).Select(added => $"{added.Name} ({added.File}:{added.Line})"));
        names += unused.Count > UnusedAdditionsShown ? $", and {unused.Count - UnusedAdditionsShown} more" : string.Empty;
        if (_store.RoundWritten(round.Plan.Id, round.Step.Id, round.At.Attempt, UnusedAdditionsRoundKind))
        {
            return result with { Restored = RunText.JoinNotes(result.Restored ?? string.Empty, $"Added but used nowhere outside the tests: {names}.") };
        }

        string note = $"The check passed, but this step added parts that no code outside the tests uses: {names}. " +
            "Compare the step's text with your code: connect each part where the step needs it (for example the event handler that opens it), or remove it. " +
            "If a part is right as it is, end with a short summary that says why.";
        _events.Record(round.At, UnusedAdditionsRoundKind,
            $"The check passed, but no code outside the tests uses these added parts: {names}. The worker gets one more round before the step is accepted.");
        return new StepCompletion(false, note, note, result.Restored);
    }

    // Empty when the rule does not apply: a tests or skeleton step, a plan without a project folder, and a step that a later step's code
    // may still build on.
    private async Task<IReadOnlyList<UnusedAdditionRules.UnusedAddition>> UnusedAdditionsAsync(AcceptedRound round, CancellationToken cancellationToken)
    {
        PlanRecord plan = round.Plan;
        PlanStep step = round.Step;
        if (string.IsNullOrWhiteSpace(plan.WorkingDirectory) || PlanTestsSteps.IsTestsKind(step) || TestFirst.IsSkeletonStep(step) ||
            plan.Steps.Any(later => later.Id > step.Id && !PlanTestsSteps.IsTestsKind(later) && (later.Files ?? []).Any(TestFirst.IsCodeFile)))
        {
            return [];
        }

        var added = new List<UnusedAdditionRules.UnusedAddition>();
        foreach (string file in round.ChangedFiles.Select(path => path.Replace('\\', '/')).Where(UnusedAdditionRules.Reads).Take(DebugOutputRules.DebugScanFiles))
        {
            if (TryReadStart(plan, file) is not { } text)
            {
                continue;
            }

            DebugBaseline before = await DebugBaselineAsync(plan, step, file, cancellationToken);
            if (before.Lines is not null || before.CreatedByStep)
            {
                added.AddRange(UnusedAdditionRules.NewNames(file, text, before.Lines is null ? null : string.Join('\n', before.Lines)));
            }
        }

        return UnusedAdditionRules.Unused(plan.WorkingDirectory, added);
    }
}
