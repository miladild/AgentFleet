namespace AgentFleet;

/// <summary>
/// What a run leaves behind when it ends: the record of a run the user stopped, the block of a run that ended unexpectedly,
/// and the tidying of its starting states and stuck-step state once it is over.
/// </summary>
internal sealed class RunEnds(FleetPlanStore store, ILogger logger, StepBaselines baselines, StuckStepGuard stuckGuard,
    PlanRunContexts contexts, ChangedFilesLog changedFiles, StepAcceptance acceptance, StepChecks checks)
{
    /// <summary>
    /// Records that the user stopped the run: its running steps are pending again, and the plan stays blocked until the user decides.
    /// </summary>
    public async Task RecordUserStopAsync(string planId)
    {
        store.Update(planId, PlanRunTransitions.StopByUser);
        store.AddEvent(planId, RunEvents.ForPlan(RunEventKind.Stopped, "Stopped by the user."));
        contexts.PlanFinished(planId, PlanStatus.Blocked, "Stopped by the user.");
        await changedFiles.RecordAsync(planId);
        logger.LogInformation("Plan {PlanId} was stopped by the user.", planId);
    }

    /// <summary>
    /// Records a run that failed outside its own handling: the running step is marked failed and the plan blocked, with the reason
    /// written into the run log, so the plan is not left marked as running.
    /// </summary>
    public async Task RecordUnexpectedStopAsync(string planId, Exception exception)
    {
        PlanRecord? failed = store.Update(planId, PlanRunTransitions.BlockAfterUnexpectedStop);
        if (failed is { Status: PlanStatus.Blocked })
        {
            string reason = $"Runner stopped unexpectedly ({exception.GetType().Name}): {exception.Message}";
            int? stepId = failed.Steps.FirstOrDefault(step => step.Status == StepStatus.Running)?.Id;
            stepId ??= failed.Steps.FirstOrDefault(step => step.Status == StepStatus.Failed)?.Id;
            store.AddEvent(planId, RunEvents.ForStep(stepId, null, null, RunEventKind.PlanBlocked, reason));
            contexts.PlanFinished(planId, PlanStatus.Blocked, reason);
            await changedFiles.RecordAsync(planId);
        }
    }

    /// <summary>
    /// Tidies up once a run is over: the starting states of a finished plan are deleted, and those of an open one are kept on disk.
    /// </summary>
    public void TidyFinishedRun(string planId)
    {
        ForgetRunBaselines(planId);
        stuckGuard.ForgetPlan(planId);
    }

    // At the end of a run a finished, rejected or missing plan loses its starting states; a plan that is still open keeps them on disk
    // and only drops them from memory, so the next run reads them back. A plan that cannot be read here keeps its folder.
    private void ForgetRunBaselines(string planId)
    {
        try
        {
            PlanRecord? plan = store.Get(planId);
            if (plan is null || plan.Status is PlanStatus.Done or PlanStatus.Rejected)
            {
                baselines.DeletePlan(planId);
                // What the acceptance rules and the checks remember about a finished plan is not needed again. An open plan keeps it:
                // a step the user retries is judged against the outcomes of the steps accepted before.
                acceptance.ForgetPlan(planId);
                checks.ForgetPlan(planId);
            }
            else
            {
                baselines.ForgetPlanMemory(planId);
            }
        }
        catch (Exception exception) when (FileErrors.IsExpectedOrJson(exception))
        {
            logger.LogWarning(exception, "Plan {PlanId} could not be read to tidy its starting states; they are kept on disk.", planId);
            baselines.ForgetPlanMemory(planId);
        }
    }
}
