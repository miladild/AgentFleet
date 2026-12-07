namespace AgentFleet;

/// <summary>Builds the plan-free description of a step that the worker workspace code works from.</summary>
internal static class WorkerStepScopes
{
    /// <summary>
    /// The test files that every accepted tests step of the plan froze, in the order the steps were accepted.
    /// </summary>
    internal static IReadOnlyList<PlanFrozenTestFile> FrozenFilesOf(this PlanRecord plan) =>
        [.. (plan.FrozenTests ?? []).SelectMany(set => set.Files)];

    /// <summary>
    /// The plan and step facts a worker needs to stage the project or recover an interrupted step, read from the plan now.
    /// The declared paths are resolved again each time they are asked for, as they always were.
    /// </summary>
    internal static WorkerStepScope ToWorkerScope(this PlanRecord plan, PlanStep step) =>
        new(plan.Id, step.Id, plan.WorkingDirectory, step.Tier, step.Files, () => FleetPlanContext.DeclaredPaths(plan, step),
            new WorkerPlanScope(plan.FrozenFilesOf(), plan.ApprovedUtc ?? plan.CreatedUtc));
}
