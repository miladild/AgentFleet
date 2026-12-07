namespace AgentFleet;

/// <summary>
/// What staging a worker's copy of a plan step, and recovering an interrupted one, need to know about the plan and the step, so
/// the workspace code names no plan type. The caller fills it in from the plan at the moment it asks. <paramref name="DeclaredPaths"/>
/// is a function, not a list, because the paths are resolved against the project folder (links, existence) each time it is called.
/// </summary>
internal sealed record WorkerStepScope(
    string PlanId,
    int StepId,
    string? WorkingDirectory,
    string Tier,
    IReadOnlyList<string> StepFiles,
    Func<IEnumerable<string>> DeclaredPaths,
    WorkerPlanScope PlanScope);
