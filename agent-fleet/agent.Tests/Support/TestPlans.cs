namespace AgentFleet.Tests;

// Plan drafts for the tests that build a plan without a plan test base. Every draft has the same fixed notes, so a test
// only names what it varies: the title, the goal, the folder and the steps.
internal static class TestPlans
{
    /// <summary>
    /// Builds a plan draft with the standard test notes (one assumption, one open question, one risk) and no diagram.
    /// </summary>
    /// <param name="title">The plan title.</param>
    /// <param name="goal">The plan goal.</param>
    /// <param name="workingDirectory">The folder the plan works in, or null when it has none.</param>
    /// <param name="steps">The plan steps.</param>
    /// <param name="recoveryScope">The optional recovery scope.</param>
    /// <param name="requirements">The optional requirements.</param>
    /// <returns>The draft, ready to pass to the plan store.</returns>
    public static PlanDraft Draft(string title, string goal, string? workingDirectory, IReadOnlyList<PlanStepInput> steps,
        string? recoveryScope = null, IReadOnlyList<string>? requirements = null) =>
        new(title, goal, workingDirectory, ["a"], ["q?"], ["r"], null, null, steps, recoveryScope, requirements);
}
