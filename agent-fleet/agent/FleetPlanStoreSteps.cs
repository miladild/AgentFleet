namespace AgentFleet;

internal static class FleetPlanStoreSteps
{
    public static PlanRecord With(PlanRecord plan, int stepId, Func<PlanStep, PlanStep> change) =>
        plan with { Steps = plan.Steps.Select(step => step.Id == stepId ? change(step) : step).ToList() };
}
