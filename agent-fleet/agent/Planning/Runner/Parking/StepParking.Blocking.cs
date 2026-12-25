namespace AgentFleet;

/// <summary>
/// Ending an attempt that cannot go on: parked or blocked, and the reason shown.
/// </summary>
internal sealed partial class StepParking
{
    /// <summary>Parks a step after too many unknown failures, with the last exception or failure text as the reason.</summary>
    internal void ParkForUnknown(PlanRecord plan, PlanStep step, int attempt, Exception? exception, string? failure)
    {
        string exceptionName = exception?.GetType().Name ?? "unclassified failure";
        string message = string.IsNullOrWhiteSpace(exception?.Message) ? failure ?? "No failure message was recorded." : exception.Message;
        string reason = $"Automatic retries stopped after five unknown failures ({exceptionName}: {RunText.Summarize(message)}). Review the run log before approving another attempt.";
        _store.AddEvent(plan.Id, RunEvents.ForStep(step.Id, attempt, step.Tier, RunEventKind.ModelFailed, reason));
        ParkStep(plan, step, reason, ParkCause.UnknownFailure);
    }

    /// <summary>Parks a step whose worker cannot run or verify it, and records the check output that shows why.</summary>
    internal void ParkForEnvironment(StepAttempt attempt, string? node, string output, string cause)
    {
        (PlanRecord plan, PlanStep step, int number, string tier) = attempt;
        string reason = $"Environment issue: {cause} Automatic retries stopped because the selected worker workspace cannot execute or verify this step. Configure or repair that worker, then retry the step.\n\nCheck output:\n{output}";
        _store.AddEvent(plan.Id,
            RunEvents.ForStep(step.Id, number, tier, RunEventKind.CheckFailed, reason)
                with { Node = node });
        _logger.LogWarning("Plan {PlanId} step {StepId} stopped early because its check needs unavailable tooling: {Cause}", plan.Id, step.Id, cause);
        ParkStep(plan, step, reason, ParkCause.EnvironmentIssue);
    }

    /// <summary>
    /// Parks a step whose attempt ended before any model was called, with the reason the attempt gave. The run log says so in the
    /// attempt's own line, so the stop is explained where the attempt is, and no repair round is charged for it.
    /// </summary>
    internal void ParkForNoModelCall(StepAttempt attempt, string? node, string? cause)
    {
        (PlanRecord plan, PlanStep step, int number, string tier) = attempt;
        string why = string.IsNullOrWhiteSpace(cause) ? "no reason was given." : cause.Trim();
        string reason = $"The attempt ended before any model was called: {why} No repair round was charged, because no model worked on " +
                        "the step and another round would meet the same reason. Fix the cause, then retry the step.";
        _store.AddEvent(plan.Id, RunEvents.ForStep(step.Id, number, tier, RunEventKind.AttemptEnded, reason) with { WorkspaceNode = node });
        _logger.LogWarning("Plan {PlanId} step {StepId} attempt {Attempt} ended before any model was called: {Cause}", plan.Id, step.Id, number, why);
        ParkStep(plan, step, reason, ParkCause.NoModelCall);
    }

    /// <summary>Parks a step whose workers used up their tries when the hub cannot take, or cannot finish, its one last try. The step does not wait for the hub.</summary>
    internal void ParkForHubUnavailable(PlanRecord plan, PlanStep step, string why) =>
        ParkStep(plan, step, $"The workers used up all their tries, and the hub could not take its one last try: {why} " +
                             "The step does not wait for the hub. Retry it when the hub is free: the workers and then the hub get fresh tries.", ParkCause.HubUnavailable);

    /// <summary>Ends a step that was due to run after the plan's run deadline, and blocks the plan unless the caller defers the block.</summary>
    internal void BlockForDeadline(PlanRecord plan, PlanStep step, int attempt, bool deferPlanBlock)
    {
        string deadline = plan.RunDeadlineUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "the plan deadline";
        string reason = $"The plan reached its run deadline ({deadline}). The current step was not started again. Review the run log and approve the plan to continue with a fresh deadline.";
        _store.AddEvent(plan.Id,
            RunEvents.ForStep(step.Id, attempt, step.Tier, RunEventKind.RunDeadlineExceeded, reason)
                with { WorkspaceNode = step.Machine });
        _store.Update(plan.Id, current => PlanRunTransitions.FailStepAtDeadline(current, step.Id, reason, deferPlanBlock));
        if (!deferPlanBlock) AddBlockedEvent(plan.Id, step, reason);
        Notify(plan, "plan-deadline", step, "run-deadline");
    }

    /// <summary>Parks a step that used up its working-time clock without passing its check, with the best round that was kept.</summary>
    internal void ParkForStepClock(PlanRecord plan, PlanStep step, int attempt, TimeSpan worked, StepCheckpoint? best)
    {
        string kept = best is null
            ? string.Empty
            : $" The project is left as it was after its best round (round {best.Round}, {best.Score.Describe()}).";
        string reason = $"Step {step.Id} ({step.Title}) used its {(int)_limits.StepClock.TotalMinutes} minutes of working time ({(int)worked.TotalMinutes} minutes of model calls and checks) " +
                        $"without passing its check, so it was not started again.{kept} Review the run log; retrying the step gives it a fresh clock.";
        _store.AddEvent(plan.Id,
            RunEvents.ForStep(step.Id, attempt, step.Tier, RunEventKind.StepTimeLimit, reason)
                with { WorkspaceNode = step.Machine });
        ParkStep(plan, step, reason, ParkCause.WorkingTime);
    }

    /// <summary>Records that the plan is blocked at a step, with the reason, in the step's context and in the run log.</summary>
    internal void AddBlockedEvent(string planId, PlanStep step, string? reason = null)
    {
        reason ??= $"Step {step.Id} ({step.Title}) did not pass after {_limits.AttemptsPerStep} attempts.";
        _contexts.StepBlocked(planId, step, reason);

        _store.AddEvent(planId, RunEvents.ForStep(step.Id, null, null, RunEventKind.PlanBlocked, reason));
        _logger.LogWarning("Plan {PlanId} is blocked at step {StepId} ({Title}).", planId, step.Id, step.Title);
    }

    /// <summary>Parks a step for a check that cannot be finished, with the given reason.</summary>
    internal void ParkForCheck(PlanRecord plan, PlanStep step, string reason) => ParkStep(plan, step, reason, ParkCause.Check);
}
