namespace AgentFleet;

/// <summary>
/// What a run leaves behind when it ends: the record of a run the user stopped, the block of a run that ended unexpectedly,
/// and the tidying of its starting states and stuck-step state once it is over.
/// </summary>
internal sealed class RunEnds(FleetPlanStore store, ILogger logger, StepBaselines baselines, StuckStepGuard stuckGuard,
    PlanRunContexts contexts, ChangedFilesLog changedFiles)
{
    // The user stopped the run: its running steps are pending again, and the plan stays blocked until the user decides.
    public async Task RecordUserStopAsync(string planId)
    {
        store.Update(planId, current => current with
        {
            Status = PlanStatus.Blocked,
            Steps = current.Steps
                .Select(step => step.Status == StepStatus.Running
                    ? step with { Status = StepStatus.Pending, Note = "Stopped by the user." }
                    : step)
                .ToList()
        });
        store.AddEvent(planId, null, null, RunEventKind.Stopped, detail: "Stopped by the user.");
        contexts.PlanFinished(planId, PlanStatus.Blocked, "Stopped by the user.");
        await changedFiles.RecordAsync(planId);
        logger.LogInformation("Plan {PlanId} was stopped by the user.", planId);
    }

    // The run failed outside its own handling: the running step is marked failed and the plan blocked, with the reason written
    // into the run log, so the plan is not left marked as running.
    public async Task RecordUnexpectedStopAsync(string planId, Exception exception)
    {
        PlanRecord? failed = store.Update(planId, plan => plan.Status is PlanStatus.Done
            ? plan
            : plan with
            {
                Status = PlanStatus.Blocked,
                Steps = plan.Steps.Select(step => step.Status == StepStatus.Running
                    ? step with { Status = StepStatus.Failed, Note = "The runner stopped unexpectedly; inspect the run log and worker workspace before retrying." }
                    : step).ToList()
            });
        if (failed is { Status: PlanStatus.Blocked })
        {
            string reason = $"Runner stopped unexpectedly ({exception.GetType().Name}): {exception.Message}";
            int? stepId = failed.Steps.FirstOrDefault(step => step.Status == StepStatus.Running)?.Id;
            stepId ??= failed.Steps.FirstOrDefault(step => step.Status == StepStatus.Failed)?.Id;
            store.AddEvent(planId, stepId, null, RunEventKind.PlanBlocked,
                detail: reason);
            contexts.PlanFinished(planId, PlanStatus.Blocked, reason);
            await changedFiles.RecordAsync(planId);
        }
    }

    // Once a run is over: the starting states of a finished plan are deleted, and those of an open one are kept on disk.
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
            }
            else
            {
                baselines.ForgetPlanMemory(planId);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            logger.LogWarning(exception, "Plan {PlanId} could not be read to tidy its starting states; they are kept on disk.", planId);
            baselines.ForgetPlanMemory(planId);
        }
    }
}
