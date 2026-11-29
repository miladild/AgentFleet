namespace AgentFleet;

// How a run starts, picks up after a restart and ends.
internal sealed partial class PlanRunner
{
    /// <summary>
    /// What a restart left behind. Returns the plan to carry on with, or null when it is now blocked because a step cannot
    /// safely be run again.
    /// </summary>
    private async Task<PlanRecord?> RecoverInterruptedStepsAsync(string planId, PlanRecord plan, CancellationToken cancellationToken)
    {
        // An interrupted worker attempt is reconciled against the hashes captured at staging. Never infer
        // that an edit is safe from event ordering alone, and never overwrite a conflicting worker copy.
        PlanStep? unsafeInterrupted = plan.Steps.FirstOrDefault(step => step.Status == StepStatus.Running &&
            HasUnsyncedInterruptedWorkspace(plan, step));
        string? recoveryBlock = null;
        if (unsafeInterrupted is not null)
        {
            recoveryBlock = await ReconcileInterruptedWorkspaceAsync(plan, unsafeInterrupted, cancellationToken);
            plan = _store.Get(planId)!;
        }
        PlanStep? unsafeReplay = plan.Steps.FirstOrDefault(step => step.Status == StepStatus.Running && (!step.RetrySafe || IsTestsStep(step)) &&
            HasInterruptedAttempt(plan, step));

        if (recoveryBlock is not null || unsafeReplay is not null)
        {
            PlanStep blockedStep = recoveryBlock is not null ? unsafeInterrupted! : unsafeReplay!;
            string reason = recoveryBlock ?? (IsTestsStep(blockedStep)
                ? "The tests step was interrupted and its original change baseline is unavailable; review it before retrying."
                : $"Step {blockedStep.Id} is not marked safe to replay after a backend restart. Its workspace was preserved; review the changes, then approve the plan to continue.");
            _store.Update(planId, current => FleetPlanStoreSteps.With(current, blockedStep.Id, step => step with
            {
                Status = StepStatus.Failed,
                Note = reason
            }) with { Status = PlanStatus.Blocked });
            AddBlockedEvent(planId, blockedStep, reason);
            await RecordChangedFilesAsync(planId);
            return null;
        }

        return plan;
    }
}
