namespace AgentFleet;

/// <summary>
/// Checks each pending step's check before the steps start, so a check that can never finish is healed or its step is parked.
/// </summary>
internal sealed partial class CheckHealer
{
    /// <summary>
    /// Before a step starts: a check that can never finish is healed, or the step is parked with the reason, instead of
    /// spending every attempt on a step that cannot pass.
    /// </summary>
    internal async Task PreflightChecksAsync(string planId, IReadOnlyList<int> stepIds, CancellationToken cancellationToken)
    {
        foreach (int stepId in stepIds)
        {
            PlanRecord plan = _store.Get(planId)!;
            PlanStep? step = plan.Steps.FirstOrDefault(candidate => candidate.Id == stepId);
            if (step is null || _options.IsTestFirstTestsStep(step) || step.Status != StepStatus.Pending || string.IsNullOrWhiteSpace(step.Verify) ||
                CheckDefects.FromCommand(step.Verify, plan.WorkingDirectory) is not { } defect)
            {
                continue;
            }

            HealOutcome outcome = await HealCheckAsync(new HealRequest(plan, step, null, step.Tier, null, null, defect, null, null, null, step.Machine),
                cancellationToken);
            if (outcome.Kind != HealKind.Healed)
            {
                _parking.ParkForCheck(plan, step, outcome.Reason ?? Park(step, defect, "No replacement was proposed.").Reason!);
            }
        }
    }
}
