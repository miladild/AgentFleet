namespace AgentFleet;

// How a run starts and ends. Recovery after a restart is in Recovery/InterruptedStepRecovery.cs.
internal sealed partial class PlanRunner
{
    /// <summary>Marks the plan running, or resumed, and opens its durable context.</summary>
    private void BeginRun(string planId, PlanRecord plan)
    {
        bool continuing = plan.Steps.Any(step => step.Status is StepStatus.Running or StepStatus.Failed or StepStatus.Parked or StepStatus.Done);
        _store.Update(planId, current => current with
        {
            Status = current.Steps.All(step => step.IsDone) ? PlanStatus.Done : PlanStatus.Running,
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
                ? $"Continuing after {plan.Steps.Count(step => step.IsDone)} finished step(s)."
                : $"{plan.Steps.Count} step(s), working in {plan.WorkingDirectory ?? "the default folder"}. Run deadline: {plan.RunDeadlineUtc:O}.");
        LogHarnessOptions(planId);

        // The plan lives in one durable context; every step and handoff is written into it.
        _contexts.RunStarted(planId, plan, continuing);
    }

    /// <summary>Nothing more can run: says whether every step is done or which ones stopped.</summary>
    private void ReportRunEnd(string planId)
    {
        PlanRecord finished = _store.Get(planId)!;
        if (finished.Steps.All(candidate => candidate.IsDone))
        {
            int reviewedSteps = finished.Steps.Count(step =>
                finished.Events?.Where(e => e.Kind == RunEventKind.StepDone && e.StepId == step.Id)
                    .LastOrDefault() is { Attempt: int attempt } && StepReview.PassedIn(finished, step.Id, attempt));
            _store.AddEvent(planId, null, null, RunEventKind.PlanDone,
                detail: $"Every step passed its check. Independent review: {reviewedSteps} of {finished.Steps.Count} steps.");
            _contexts.PlanFinished(planId, PlanStatus.Done, "Every step passed its check.");
            _parking.Notify(finished, "plan-done");
        }
        else
        {
            _parking.EndWithStoppedSteps(finished);
        }
    }
}
