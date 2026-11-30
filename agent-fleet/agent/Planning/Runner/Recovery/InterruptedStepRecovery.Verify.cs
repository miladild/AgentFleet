namespace AgentFleet;

internal sealed partial class InterruptedStepRecovery
{
    private async Task<string?> VerifyRecoveredEditsAsync(PlanRecord plan, PlanStep step, int attempt, PlanRunEvent staged,
        WorkerWorkspaceBaseline baseline, IWorkerWorkspaceSession session, WorkerWorkspaceRecoveryAnalysis analysis, CancellationToken cancellationToken)
    {
        try
        {
            _contexts.Reopen(plan);
            bool final = step.Id == plan.Steps.Max(candidate => candidate.Id);
            StepCompletion check = await RunRecoveredCheckAsync(plan, step, attempt, staged, baseline, session, final, cancellationToken);
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.WorkspaceSynced, step.Tier, baseline.Machine,
                "Synced the reconciled worker workspace after restart verification.",
                modelNode: staged.ModelNode, workspaceNode: baseline.Machine);
            _store.DeleteWorkerBaseline(plan.Id, step.Id, attempt);
            await _machines.RefreshFromHubWithReconnectAsync(plan, step, attempt, session, cancellationToken, cancellationToken);

            var recoveredAttempt = new ModelAttemptResult(step.Id, "Recovered worker edits after a backend restart.", null,
                ShouldVerify: true, Machine: baseline.Machine, ModelNode: staged.ModelNode,
                EditToolCalled: true);
            long? verification = _contexts.CheckResult(plan, step, attempt, check, staged.ModelNode);
            // The recovered edits are a round of the step's current rung: a failed check counts against its budget.
            RepairPosition position = RepairLadder.PositionFrom(_store.StepEventsSinceRetry(plan.Id, step.Id));
            await _rounds.RecordClassifiedAsync(plan, step, attempt, recoveredAttempt,
                check.Output ?? check.Message, check.Done, analysis.ChangedFiles, position.Rung, position.RoundsInRung + 1);
            if (check.Done)
            {
                RecordPassedRecoveredCheck(plan, step, attempt, check, staged, baseline, verification, final);
                return null;
            }

            return HandleFailedRecoveredCheck(plan, step, attempt, check, staged, baseline, final);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Could not verify reconciled worker edits for plan {PlanId} step {StepId}.", plan.Id, step.Id);
            return $"Step {step.Id} worker edits were recovered but restart verification failed ({exception.GetType().Name}: {exception.Message}). The workspace was preserved for review.";
        }
        finally
        {
            session.Dispose();
        }
    }

    // The ambient session scope covers only the check and the hub sync, and both finish before this method returns.
    private async Task<StepCompletion> RunRecoveredCheckAsync(PlanRecord plan, PlanStep step, int attempt, PlanRunEvent staged,
        WorkerWorkspaceBaseline baseline, IWorkerWorkspaceSession session, bool final, CancellationToken cancellationToken)
    {
        using (session.Enter())
        {
            if (final)
                _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.FinalValidationStarted, step.Tier,
                    detail: $"Runner is rechecking `{step.Verify}` on reconciled worker edits.",
                    modelNode: staged.ModelNode, workspaceNode: baseline.Machine);
            StepCompletion check = await _tools.TryCompleteStepAsync(plan.Id, step.Id,
                "Recovered worker edits after a backend restart.", cancellationToken, _startingState.FilesToCreate(plan, step), deferCommit: true);
            await _machines.SyncToHubWithReconnectAsync(plan, step, attempt, session, cancellationToken, cancellationToken);
            return check;
        }
    }

    private void RecordPassedRecoveredCheck(PlanRecord plan, PlanStep step, int attempt, StepCompletion check, PlanRunEvent staged,
        WorkerWorkspaceBaseline baseline, long? verification, bool final)
    {
        _tools.CommitStepDone(plan.Id, step.Id, "Recovered worker edits.");
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.CheckPassed, step.Tier,
            detail: final ? $"Final validation passed: `{step.Verify}`." : $"`{step.Verify}` passed after worker recovery.",
            modelNode: staged.ModelNode, workspaceNode: baseline.Machine);
        if (final)
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.FinalValidationPassed, step.Tier,
                detail: $"`{step.Verify}` passed on the reconciled worker snapshot.",
                modelNode: staged.ModelNode, workspaceNode: baseline.Machine);
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.StepDone, step.Tier,
            detail: _startingState.StepDoneDetail(plan, step, attempt, check.Restored));
        _contexts.StepDone(plan, step, verification, staged.ModelNode ?? baseline.Machine);
        // After the step-done note: the note reads the stray files from the starting state.
        _baselines.Forget(plan.Id, step.Id);
    }

    private string? HandleFailedRecoveredCheck(PlanRecord plan, PlanStep step, int attempt, StepCompletion check, PlanRunEvent staged,
        WorkerWorkspaceBaseline baseline, bool final)
    {
        string failure = _startingState.WithStrayNote(plan, step, check.Output ?? check.Message);
        if (EnvironmentProblems.BlockReason(failure) is { } environmentReason)
        {
            return $"Environment issue: {environmentReason} Automatic retries stopped because the selected worker workspace cannot execute or verify this step. Configure or repair that worker, then retry the step.\n\nCheck output:\n{failure}";
        }

        _store.AddEvent(plan.Id, step.Id, attempt,
            final ? RunEventKind.FinalValidationFailed : RunEventKind.CheckFailed,
            step.Tier, node: staged.ModelNode ?? baseline.Machine, detail: failure,
            modelNode: staged.ModelNode, workspaceNode: baseline.Machine);
        if (!step.RetrySafe)
            return $"Step {step.Id} is not marked safe to replay after restart verification failed. The recovered worker edits were kept for review: {failure}";
        _store.Update(plan.Id, current => current.WithStep(step.Id, currentStep => currentStep with
        {
            Status = StepStatus.Pending,
            Attempts = attempt,
            Note = failure
        }));
        return null;
    }
}
