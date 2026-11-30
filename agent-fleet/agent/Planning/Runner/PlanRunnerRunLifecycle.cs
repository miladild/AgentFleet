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
            // The interrupted step's starting state is checked before its worker edits are reconciled, and marked as stopped after.
            await EnterStepAsync(plan, unsafeInterrupted, Math.Max(1, unsafeInterrupted.Attempts), cancellationToken);
            try
            {
                recoveryBlock = await ReconcileInterruptedWorkspaceAsync(plan, unsafeInterrupted, cancellationToken);
            }
            finally
            {
                LeaveStep(planId, unsafeInterrupted.Id);
            }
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
            // A step blocked here was not entered by the reconcile above, so its starting state is checked and marked now: a change made
            // while it is blocked is then noticed when it is retried, and a change made while the runner was down is not charged to it.
            bool enteredNow = recoveryBlock is null;
            if (enteredNow)
            {
                await EnterStepAsync(plan, blockedStep, Math.Max(1, blockedStep.Attempts), cancellationToken);
            }

            _store.Update(planId, current => FleetPlanStoreSteps.With(current, blockedStep.Id, step => step with
            {
                Status = StepStatus.Failed,
                Note = reason
            }) with { Status = PlanStatus.Blocked });
            if (enteredNow)
            {
                LeaveStep(planId, blockedStep.Id);
            }
            AddBlockedEvent(planId, blockedStep, reason);
            await RecordChangedFilesAsync(planId);
            return null;
        }

        return plan;
    }

    /// <summary>Marks the plan running, or resumed, and opens its durable context.</summary>
    private void BeginRun(string planId, PlanRecord plan)
    {
        bool continuing = plan.Steps.Any(step => step.Status is StepStatus.Running or StepStatus.Failed or StepStatus.Parked or StepStatus.Done);
        _lastFailures[planId] = LastFailures(plan);
        _store.Update(planId, current => current with
        {
            Status = current.Steps.All(step => step.Status == StepStatus.Done) ? PlanStatus.Done : PlanStatus.Running,
            Steps = current.Steps
                .Select(step => step.Status is StepStatus.Running or StepStatus.Failed ? step with { Status = StepStatus.Pending } : step)
                .ToList()
        });
        _store.AddEvent(
            planId,
            null,
            null,
            continuing ? RunEventKind.Resumed : RunEventKind.RunStarted,
            detail: continuing
                ? $"Continuing after {plan.Steps.Count(step => step.Status == StepStatus.Done)} finished step(s)."
                : $"{plan.Steps.Count} step(s), working in {plan.WorkingDirectory ?? "the default folder"}. Run deadline: {plan.RunDeadlineUtc:O}.");
        LogHarnessOptions(planId);

        // The plan lives in one durable context; every step and handoff is written into it.
        if (_recorder?.ResolveContext(_store.Get(planId) ?? plan) is { } contextId)
        {
            _contexts[planId] = contextId;
            _recorder.RunStarted(contextId, _store.Get(planId) ?? plan, continuing);
        }
    }

    /// <summary>Nothing more can run: says whether every step is done or which ones stopped.</summary>
    private void ReportRunEnd(string planId)
    {
        PlanRecord finished = _store.Get(planId)!;
        if (finished.Steps.All(candidate => candidate.Status == StepStatus.Done))
        {
            int reviewedSteps = finished.Steps.Count(step =>
                finished.Events?.Where(e => e.Kind == RunEventKind.StepDone && e.StepId == step.Id)
                    .LastOrDefault() is { Attempt: int attempt } && HasPassedReview(finished, step.Id, attempt));
            _store.AddEvent(planId, null, null, RunEventKind.PlanDone,
                detail: $"Every step passed its check. Independent review: {reviewedSteps} of {finished.Steps.Count} steps.");
            FinishInContext(planId, PlanStatus.Done, "Every step passed its check.");
            Notify(finished, "plan-done");
        }
        else
        {
            EndWithStoppedSteps(finished);
        }
    }
}
