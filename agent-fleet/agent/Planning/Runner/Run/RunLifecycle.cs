namespace AgentFleet;

/// <summary>
/// How a run starts and ends, and the run-log lines that say so: the start or resumption, the hardening options it uses,
/// the hub mode, and the end with its done or stopped steps. Recovery after a restart is in Recovery/InterruptedStepRecovery.cs.
/// </summary>
internal sealed class RunLifecycle(FleetPlanStore store, HubModeLog hubMode, PlanRunContexts contexts, StepParking parking,
    PlanRunnerOptions options)
{
    /// <summary>The run-log kind of the line that names the hardening options a run used.</summary>
    private const string HarnessOptionsKind = "harness-options";

    /// <summary>Marks the plan running, or resumed, and opens its durable context.</summary>
    public void BeginRun(string planId, PlanRecord plan)
    {
        bool continuing = plan.Steps.Any(step => step.Status is StepStatus.Running or StepStatus.Failed or StepStatus.Parked or StepStatus.Done);
        store.Update(planId, current => current with
        {
            Status = current.Steps.All(step => step.IsDone) ? PlanStatus.Done : PlanStatus.Running,
            Steps = current.Steps
                .Select(step => step.Status is StepStatus.Running or StepStatus.Failed ? step with { Status = StepStatus.Pending } : step)
                .ToList()
        });
        store.AddEvent(
            planId,
            null,
            null,
            continuing ? RunEventKind.Resumed : RunEventKind.RunStarted,
            detail: continuing
                ? $"Continuing after {plan.Steps.Count(step => step.IsDone)} finished step(s)."
                : $"{plan.Steps.Count} step(s), working in {plan.WorkingDirectory ?? "the default folder"}. Run deadline: {plan.RunDeadlineUtc:O}.");
        LogHarnessOptions(planId);

        // The plan lives in one durable context; every step and handoff is written into it.
        contexts.RunStarted(planId, plan, continuing);
    }

    // Written once at the start of every run, so two runs can be compared knowing which parts were on.
    private void LogHarnessOptions(string planId)
    {
        store.AddEvent(planId, null, null, HarnessOptionsKind, detail: options.Harness.Describe());
        hubMode.RunStarted(planId);
    }

    // Nothing can run now. The run is closed in one update, so a step the user retried a moment ago is not missed. Returns true when
    // nothing is left to run; a plan with steps still open is blocked by the same update.
    public bool CloseRunIfNothingReady(string planId)
    {
        bool nothingElse = false;
        store.Update(planId, latest =>
        {
            nothingElse = !latest.Steps.Any(candidate => candidate.Status == StepStatus.Pending && PlanGraph.IsReady(latest, candidate));
            return nothingElse && latest.Steps.Any(candidate => !candidate.IsDone)
                ? latest with { Status = PlanStatus.Blocked }
                : latest;
        });
        return nothingElse;
    }

    /// <summary>Nothing more can run: says whether every step is done or which ones stopped.</summary>
    public void ReportRunEnd(string planId)
    {
        PlanRecord finished = store.Get(planId)!;
        if (finished.Steps.All(candidate => candidate.IsDone))
        {
            int reviewedSteps = finished.Steps.Count(step =>
                finished.Events?.Where(e => e.Kind == RunEventKind.StepDone && e.StepId == step.Id)
                    .LastOrDefault() is { Attempt: int attempt } && StepReview.PassedIn(finished, step.Id, attempt));
            store.AddEvent(planId, null, null, RunEventKind.PlanDone,
                detail: $"Every step passed its check. Independent review: {reviewedSteps} of {finished.Steps.Count} steps.");
            contexts.PlanFinished(planId, PlanStatus.Done, "Every step passed its check.");
            parking.Notify(finished, "plan-done");
        }
        else
        {
            parking.EndWithStoppedSteps(finished);
        }
    }
}
