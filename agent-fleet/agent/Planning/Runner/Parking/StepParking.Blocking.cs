namespace AgentFleet;

// Ending an attempt that cannot go on: parked or blocked, and the reason shown.
internal sealed partial class StepParking
{
    internal void ParkForUnknown(PlanRecord plan, PlanStep step, int attempt, Exception? exception, string? failure)
    {
        string exceptionName = exception?.GetType().Name ?? "unclassified failure";
        string message = string.IsNullOrWhiteSpace(exception?.Message) ? failure ?? "No failure message was recorded." : exception.Message;
        string reason = $"Automatic retries stopped after five unknown failures ({exceptionName}: {RunText.Summarize(message)}). Review the run log before approving another attempt.";
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.ModelFailed, step.Tier,
            detail: reason);
        ParkStep(plan, step, reason, "unknown-failure");
    }

    internal void ParkForEnvironment(
        PlanRecord plan,
        PlanStep step,
        int attempt,
        string tier,
        string? node,
        string output,
        string cause)
    {
        string reason = $"Environment issue: {cause} Automatic retries stopped because the selected worker workspace cannot execute or verify this step. Configure or repair that worker, then retry the step.\n\nCheck output:\n{output}";
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.CheckFailed, tier, node, reason);
        _logger.LogWarning("Plan {PlanId} step {StepId} stopped early because its check needs unavailable tooling: {Cause}", plan.Id, step.Id, cause);
        ParkStep(plan, step, reason, "environment");
    }

    internal void BlockForDeadline(PlanRecord plan, PlanStep step, int attempt, bool deferPlanBlock)
    {
        string deadline = plan.RunDeadlineUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") ?? "the plan deadline";
        string reason = $"The plan reached its run deadline ({deadline}). The current step was not started again. Review the run log and approve the plan to continue with a fresh deadline.";
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.RunDeadlineExceeded, step.Tier,
            detail: reason, modelNode: null, workspaceNode: step.Machine);
        _store.Update(plan.Id, current => current.WithStep(step.Id, currentStep => currentStep with
        {
            Status = StepStatus.Failed,
            Note = reason
        }) with { Status = deferPlanBlock ? PlanStatus.Running : PlanStatus.Blocked });
        if (!deferPlanBlock) AddBlockedEvent(plan.Id, step, reason);
        Notify(plan, "plan-deadline", step, "run-deadline");
    }

    internal void ParkForStepClock(PlanRecord plan, PlanStep step, int attempt, TimeSpan worked, StepCheckpoint? best)
    {
        string kept = best is null
            ? string.Empty
            : $" The project is left as it was after its best round (round {best.Round}, {best.Score.Describe()}).";
        string reason = $"Step {step.Id} ({step.Title}) used its {(int)_options.StepClock.TotalMinutes} minutes of working time ({(int)worked.TotalMinutes} minutes of model calls and checks) " +
                        $"without passing its check, so it was not started again.{kept} Review the run log; retrying the step gives it a fresh clock.";
        _store.AddEvent(plan.Id, step.Id, attempt, RunEventKind.StepTimeLimit, step.Tier,
            detail: reason, modelNode: null, workspaceNode: step.Machine);
        ParkStep(plan, step, reason, "working-time");
    }

    internal void AddBlockedEvent(string planId, PlanStep step, string? reason = null)
    {
        reason ??= $"Step {step.Id} ({step.Title}) did not pass after {PlanRunner.MaxAttemptsPerStep} attempts.";
        _contexts.StepBlocked(planId, step, reason);

        _store.AddEvent(planId, step.Id, null, RunEventKind.PlanBlocked, detail: reason);
        _logger.LogWarning("Plan {PlanId} is blocked at step {StepId} ({Title}).", planId, step.Id, step.Title);
    }

    internal void ParkForCheck(PlanRecord plan, PlanStep step, string reason) => ParkStep(plan, step, reason, "check");
}
