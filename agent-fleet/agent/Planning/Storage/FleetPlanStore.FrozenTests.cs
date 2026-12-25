namespace AgentFleet;

/// <summary>Keeps the hashes of the test files a plan's accepted tests steps froze, so a later step cannot silently change them.</summary>
internal sealed partial class FleetPlanStore
{
    /// <summary>
    /// Records the test files an accepted tests step froze. A set for the same step replaces the earlier one. A file an earlier set
    /// already froze keeps the content that set accepted: two sets could demand different content for one file, and no restore
    /// could satisfy both.
    /// </summary>
    public PlanRecord? AddFrozenTests(string id, PlanFrozenTestSet set) =>
        Update(id, current =>
        {
            List<PlanFrozenTestSet> others = [.. (current.FrozenTests ?? []).Where(existing => existing.StepId != set.StepId)];
            HashSet<string> frozenBefore = others.SelectMany(existing => existing.Files.Select(file => file.Path)).ToHashSet(StringComparer.Ordinal);
            PlanFrozenTestSet kept = set with { Files = [.. set.Files.Where(file => !frozenBefore.Contains(file.Path))] };
            return current with { FrozenTests = [.. others, kept] };
        });

    /// <summary>
    /// Opens the fixed tests of a tests step again: they are no longer fixed, and that step and the step that could not pass them both get a
    /// fresh start. The tests' writer finds in the log what is wrong with them.
    /// </summary>
    public void ReopenTests(string id, int testsStepId, int stepId, string whatIsWrong)
    {
        Update(id, current =>
        {
            PlanRecord open = current with { FrozenTests = [.. (current.FrozenTests ?? []).Where(set => set.StepId != testsStepId)] };
            return PlanTransitions.RetryStepAutomatically(PlanTransitions.RetryStepAutomatically(open, testsStepId).Plan, stepId).Plan;
        });
        AddEvent(id, RunEvents.TestsReopened(stepId, $"The fixed tests of step {testsStepId} are wrong. This step's work was taken back, and it starts again when they are corrected."));
        AddEvent(id, RunEvents.TestsReopened(testsStepId, "A second model finds these fixed tests wrong. They go back to their writer once, and are then reviewed and fixed again."));
        AddEvent(id, RunEvents.ForStep(testsStepId, null, null, RunEventKind.CheckFailed, whatIsWrong));
    }
}
