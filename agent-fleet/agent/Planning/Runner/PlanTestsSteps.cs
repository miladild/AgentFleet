namespace AgentFleet;

/// <summary>
/// The two meanings of "a tests step". The kind is what the plan file says a step is; the test-first tests step also needs the
/// test-first mode to be on (PlanRunnerOptions.IsTestFirstTestsStep).
/// </summary>
internal static class PlanTestsSteps
{
    /// <summary>Whether the step is of kind "tests", whatever the test-first mode.</summary>
    public static bool IsTestsKind(PlanStep step) => step.Kind == "tests";
}
