namespace AgentFleet;

/// <summary>
/// The reconcile part of the interrupted-step recovery: it compares a worker's files with the baseline staged before the stop,
/// and decides what can carry on.
/// </summary>
internal sealed partial class InterruptedStepRecovery
{
    private async Task<string?> ReconcileInterruptedWorkspaceAsync(PlanRecord plan, PlanStep step, CancellationToken cancellationToken)
    {
        if (_options.IsTestFirstTestsStep(step))
            return $"Step {step.Id} was interrupted while writing tests. The original change baseline is unavailable; review it before retrying.";

        PlanRunEvent? staged = (plan.Events ?? [])
            .Where(runEvent => runEvent.StepId == step.Id && runEvent.Kind == RunEventKind.WorkspaceStaged && runEvent.Attempt is not null)
            .OrderByDescending(runEvent => runEvent.AtUtc)
            .FirstOrDefault();
        if (staged?.Attempt is not { } attempt || _services.Workers is null)
            return $"Step {step.Id} was interrupted in a worker workspace without a recoverable staged baseline. The workspace was preserved for review.";

        WorkerWorkspaceBaseline? baseline = _store.GetWorkerBaseline(plan.Id, step.Id, attempt);
        if (baseline is null)
            return $"Step {step.Id} was interrupted before its staged baseline could be read. The worker workspace was preserved for review.";

        WorkerWorkspaceResume resumed;
        try
        {
            resumed = await _services.Workers.ResumeInterruptedAsync(plan.ToWorkerScope(step), baseline, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogWarning(exception, "Could not reconcile interrupted worker {Machine} for plan {PlanId} step {StepId}.", baseline.Machine, plan.Id, step.Id);
            return $"Step {step.Id} worker recovery could not compare its staged files ({exception.GetType().Name}: {exception.Message}). The workspace was preserved for review.";
        }

        WorkerWorkspaceRecoveryAnalysis analysis = resumed.Analysis;
        if (!analysis.Safe)
            return ConflictRecoveryReason(step, analysis);

        RecordWorkspaceReconciled(new StepAttempt(plan, step, attempt, step.Tier), staged, baseline, analysis);

        if (analysis.ChangedFiles.Count == 0)
            return HandleUnchangedWorkerFiles(plan, step, attempt, resumed);

        return await VerifyRecoveredEditsAsync(new RecoveryAttempt(plan, step, attempt, staged, baseline), resumed.Session!, analysis, cancellationToken);
    }

    private void RecordWorkspaceReconciled(StepAttempt attempt, PlanRunEvent staged, WorkerWorkspaceBaseline baseline,
        WorkerWorkspaceRecoveryAnalysis analysis)
    {
        (PlanRecord plan, PlanStep step, int number, string tier) = attempt;
        string detail = analysis.ChangedFiles.Count == 0
            ? "The interrupted worker files match their saved staged baseline. The workspace was safely re-staged from the hub."
            : $"Recovered the interrupted worker edits and re-staged the hub snapshot: {string.Join(", ", analysis.ChangedFiles.Take(20))}.";
        _store.AddEvent(plan.Id,
            RunEvents.ForStep(step.Id, number, tier, RunEventKind.WorkspaceReconciled, detail)
                with { Node = baseline.Machine, ModelNode = staged.ModelNode, WorkspaceNode = baseline.Machine });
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
        _store.Update(plan.Id, current => PlanRunTransitions.RequeueStep(current, step.Id, Math.Max(0, attempt - 1)));
        return null;
    }
}
