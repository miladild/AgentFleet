using Renci.SshNet.Common;

namespace AgentFleet;

// A step that was interrupted, by a restart for example: what is safe to carry on with.
internal sealed partial class PlanRunner
{
    private async Task<string?> ReconcileInterruptedWorkspaceAsync(PlanRecord plan, PlanStep step, CancellationToken cancellationToken)
    {
        if (IsTestsStep(step))
            return $"Step {step.Id} was interrupted while writing tests. The original change baseline is unavailable; review it before retrying.";

        PlanRunEvent? staged = (plan.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Kind == RunEventKind.WorkspaceStaged && runEvent.Attempt is not null)
            .OrderByDescending(runEvent => runEvent.AtUtc)
            .FirstOrDefault();
        if (staged?.Attempt is not { } attempt || _workerWorkspaces is null)
            return $"Step {step.Id} was interrupted in a worker workspace without a recoverable staged baseline. The workspace was preserved for review.";

        WorkerWorkspaceBaseline? baseline = _store.GetWorkerBaseline(plan.Id, step.Id, attempt);
        if (baseline is null)
            return $"Step {step.Id} was interrupted before its staged baseline could be read. The worker workspace was preserved for review.";

        WorkerWorkspaceResume resumed;
        try
        {
            resumed = await _workerWorkspaces.ResumeInterruptedAsync(plan, step, baseline, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Could not reconcile interrupted worker {Machine} for plan {PlanId} step {StepId}.", baseline.Machine, plan.Id, step.Id);
            return $"Step {step.Id} worker recovery could not compare its staged files ({exception.GetType().Name}: {exception.Message}). The workspace was preserved for review.";
        }

        WorkerWorkspaceRecoveryAnalysis analysis = resumed.Analysis;
        if (!analysis.Safe)
            return ConflictRecoveryReason(step, analysis);

        string detail = analysis.ChangedFiles.Count == 0
            ? "The interrupted worker files match their saved staged baseline. The workspace was safely re-staged from the hub."
            : $"Recovered the interrupted worker edits and re-staged the hub snapshot: {string.Join(", ", analysis.ChangedFiles.Take(20))}.";
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.WorkspaceReconciled, step.Tier,
            node: baseline.Machine, detail: detail, modelNode: staged.ModelNode, workspaceNode: baseline.Machine);

        if (analysis.ChangedFiles.Count == 0)
            return HandleUnchangedWorkerFiles(plan, step, attempt, resumed);

        return await VerifyRecoveredEditsAsync(plan, step, attempt, staged, baseline, resumed.Session!, analysis, cancellationToken);
    }

    private static string ConflictRecoveryReason(PlanStep step, WorkerWorkspaceRecoveryAnalysis analysis)
    {
        string conflicts = string.Join(", ", analysis.Conflicts.Take(20));
        return $"Step {step.Id} was interrupted with worker changes that conflict with the hub or are outside the step's declared files: {conflicts}. Nothing was overwritten; review the worker workspace.";
    }

    // The worker files match their saved baseline: nothing to verify, so the step either goes again or waits for a decision.
    private string? HandleUnchangedWorkerFiles(PlanRecord plan, PlanStep step, int attempt, WorkerWorkspaceResume resumed)
    {
        resumed.Session?.Dispose();
        _store.DeleteWorkerBaseline(plan.Id, step.Id, attempt);
        if (!step.RetrySafe && !RoundMadeNoChangingCall(_store.Get(plan.Id) ?? plan, step, attempt))
            return $"Step {step.Id} has no worker edits to recover, but it is not marked safe to replay after an uncertain outcome. Review it before retrying.";
        _store.Update(plan.Id, current => FleetPlanStoreSteps.With(current, step.Id, currentStep => currentStep with
        {
            Status = StepStatus.Pending,
            Attempts = Math.Max(0, attempt - 1)
        }));
        return null;
    }

    private async Task<string?> VerifyRecoveredEditsAsync(PlanRecord plan, PlanStep step, int attempt, PlanRunEvent staged,
        WorkerWorkspaceBaseline baseline, IWorkerWorkspaceSession session, WorkerWorkspaceRecoveryAnalysis analysis, CancellationToken cancellationToken)
    {
        try
        {
            if (_recorder?.ResolveContext(_store.Get(plan.Id) ?? plan) is { } contextId)
                _contexts[plan.Id] = contextId;
            bool final = step.Id == plan.Steps.Max(candidate => candidate.Id);
            StepCompletion check = await RunRecoveredCheckAsync(plan, step, attempt, staged, baseline, session, final, cancellationToken);
            _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.WorkspaceSynced, step.Tier, baseline.Machine,
                "Synced the reconciled worker workspace after restart verification.",
                modelNode: staged.ModelNode, workspaceNode: baseline.Machine);
            _store.DeleteWorkerBaseline(plan.Id, step.Id, attempt);
            await RefreshFromHubWithReconnectAsync(plan, step, attempt, session, cancellationToken, cancellationToken);

            var recoveredAttempt = new ModelAttemptResult(step.Id, "Recovered worker edits after a backend restart.", null,
                ShouldVerify: true, Machine: baseline.Machine, ModelNode: staged.ModelNode,
                EditToolCalled: true);
            long? verification = RecordCheck(plan, step, attempt, check, staged.ModelNode);
            // The recovered edits are a round of the step's current rung: a failed check counts against its budget.
            RepairPosition position = RepairLadder.PositionFrom(StepEventsSinceRetry(plan.Id, step.Id));
            await RecordRoundClassifiedAsync(plan, step, attempt, recoveredAttempt,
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
                "Recovered worker edits after a backend restart.", cancellationToken, FilesToCreate(plan, step), deferCommit: true);
            await SyncToHubWithReconnectAsync(plan, step, attempt, session, cancellationToken, cancellationToken);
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
            detail: StepDoneDetail(plan, step, attempt, check.Restored));
        RecordStepDone(plan, step, verification, staged.ModelNode ?? baseline.Machine);
        // After the step-done note: the note reads the stray files from the starting state.
        _baselines.Forget(plan.Id, step.Id);
    }

    private string? HandleFailedRecoveredCheck(PlanRecord plan, PlanStep step, int attempt, StepCompletion check, PlanRunEvent staged,
        WorkerWorkspaceBaseline baseline, bool final)
    {
        string failure = WithStrayNote(plan, step, check.Output ?? check.Message);
        if (EnvironmentBlockReason(failure) is { } environmentReason)
        {
            return $"Environment issue: {environmentReason} Automatic retries stopped because the selected worker workspace cannot execute or verify this step. Configure or repair that worker, then retry the step.\n\nCheck output:\n{failure}";
        }

        _store.AddEvent(plan.Id, step.Id, attempt,
            final ? RunEventKind.FinalValidationFailed : RunEventKind.CheckFailed,
            step.Tier, node: staged.ModelNode ?? baseline.Machine, detail: failure,
            modelNode: staged.ModelNode, workspaceNode: baseline.Machine);
        if (!step.RetrySafe)
            return $"Step {step.Id} is not marked safe to replay after restart verification failed. The recovered worker edits were kept for review: {failure}";
        _store.Update(plan.Id, current => FleetPlanStoreSteps.With(current, step.Id, currentStep => currentStep with
        {
            Status = StepStatus.Pending,
            Attempts = attempt,
            Note = failure
        }));
        return null;
    }

    // The run log is the only record of an interrupted round's tool calls. The round is known to have made no changing call only
    // when its staging left the logged mark and no changing call was logged after that mark. A round without the mark is unknown
    // (it ran before this record existed, or it never got as far as staging) and stays blocked for a step not marked safe to replay.
    private static bool RoundMadeNoChangingCall(PlanRecord plan, PlanStep step, int attempt)
    {
        PlanRunEvent[] events = (plan.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Attempt == attempt)
            .ToArray();
        int mark = Array.FindLastIndex(events, runEvent => runEvent.Kind == ToolLoggedEvent);
        return mark >= 0 && !events.Skip(mark + 1).Any(runEvent => runEvent.Kind == ChangingToolEvent);
    }

    private bool HasPriorAttempt(string planId, int stepId) =>
        _store.Get(planId)?.Events?.Any(runEvent =>
            runEvent.StepId == stepId && (runEvent.Kind is RunEventKind.AttemptStarted or RunEventKind.AttemptEnded)) == true;

    private static bool HasUnsyncedInterruptedWorkspace(PlanRecord plan, PlanStep step)
    {
        PlanRunEvent? latestWorkerAttempt = (plan.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Kind == RunEventKind.WorkspaceStaged)
            .OrderByDescending(runEvent => runEvent.AtUtc)
            .FirstOrDefault();
        if (latestWorkerAttempt is null || latestWorkerAttempt.Attempt is not { } attempt) return false;

        return !(plan.Events ?? []).Any(runEvent => runEvent.StepId == step.Id && runEvent.Attempt == attempt &&
            (runEvent.Kind is RunEventKind.WorkspaceSynced or RunEventKind.WorkspaceReconciled) &&
            runEvent.AtUtc >= latestWorkerAttempt.AtUtc);
    }

    private static bool HasInterruptedAttempt(PlanRecord plan, PlanStep step)
    {
        PlanRunEvent? latestAttempt = (plan.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Kind == RunEventKind.AttemptStarted)
            .OrderByDescending(runEvent => runEvent.AtUtc)
            .FirstOrDefault();
        if (latestAttempt is null) return false;
        PlanRunEvent[] attemptEvents = (plan.Events ?? []).Where(runEvent => runEvent.StepId == step.Id &&
            runEvent.Attempt == latestAttempt.Attempt).ToArray();
        if (!attemptEvents.Any(runEvent => runEvent.Kind == RunEventKind.WorkspaceStaged) &&
            attemptEvents.Any(runEvent => runEvent.Kind == RunEventKind.WorkspaceFailed)) return false;
        return !attemptEvents.Any(runEvent => runEvent.Kind == RunEventKind.StepDone);
    }
}
